"""Fixed stdin/stdout protocol used by the private Lab worker. No host paths."""
import base64
import csv
import io
import json
import logging
import math
from pathlib import Path
import re
import sys
import unicodedata
from zipfile import ZipFile

INPUT_LIMIT = 5 * 1024 * 1024
TEXT_LIMIT = 60000
FILE_LIMIT = 2 * 1024 * 1024
NAVY, TEAL, LIGHT, INK = '173552', '087769', 'E9F4F3', '243D52'
FONT = 'Microsoft YaHei'
NO_XML = re.compile('[\x00-\x08\x0b\x0c\x0e-\x1f\ufffe\uffff\ud800-\udfff]')


class Refused(Exception):
    """Only these constant error codes cross the process boundary."""


def check_office(data, fmt):
    # Just read ZIP members. No extraction, shell or relationship fetching.
    from defusedxml import ElementTree as safe_xml
    from defusedxml.common import DefusedXmlException
    with ZipFile(io.BytesIO(data)) as bundle:
        members = bundle.infolist()
        if len(members) > 1400 or sum(x.file_size for x in members) > 32 * 1024 * 1024:
            raise Refused('too_large')
        names = set()
        for item in members:
            name = item.filename.casefold()
            if (name in names or name.startswith(('/', '\\')) or ':' in name or '\\' in name
                    or '..' in name.split('/') or item.flag_bits & 1 or 'vbaproject' in name
                    or '/activex/' in name or '/embeddings/' in name or '/externallinks/' in name):
                raise Refused('unsafe')
            names.add(name)
            if name.endswith(('.xml', '.rels', '.vml')):
                if item.file_size > 10 * 1024 * 1024:
                    raise Refused('too_large')
                try:
                    doc = safe_xml.fromstring(bundle.read(item), forbid_dtd=True)
                except DefusedXmlException:
                    raise Refused('unsafe') from None
                if name.endswith('.rels'):
                    for rel in doc:
                        target = rel.get('Target', '').strip()
                        if (rel.get('TargetMode', '').casefold() == 'external'
                                or ':' in target or target.startswith(('//', '\\'))):
                            raise Refused('unsafe')
                if name == '[content_types].xml' and any(
                        'macroenabled' in node.get('ContentType', '').casefold() for node in doc):
                    raise Refused('unsafe')
        if {'docx': 'word/document.xml', 'xlsx': 'xl/workbook.xml',
                'pptx': 'ppt/presentation.xml'}[fmt] not in names:
            raise Refused('format')


def rows(table):
    for row in table.rows:
        yield ' | '.join(c.text.strip() for c in row.cells)


def read_lines(fmt, data):
    if fmt in ('txt', 'md', 'csv', 'log'):
        try:
            content = data.decode('utf-8-sig')
        except UnicodeDecodeError:
            raise Refused('encoding') from None
        if '\x00' in content:
            raise Refused('encoding')
        if fmt == 'csv':
            for row in csv.reader(io.StringIO(content)):
                yield ' | '.join(row)
        else:
            yield content
        return
    if fmt == 'pdf':
        from pypdf import PdfReader
        if not data.startswith(b'%PDF-'):
            raise Refused('format')
        pdf = PdfReader(io.BytesIO(data))
        if pdf.is_encrypted:
            raise Refused('encrypted')
        if len(pdf.pages) > 120:
            raise Refused('too_large')
        found = False
        for number, page in enumerate(pdf.pages, 1):
            text = page.extract_text().strip()
            if text:
                found = True
                yield '第 %d 页\n%s' % (number, text)
        if not found:
            raise Refused('no_text')
        return
    check_office(data, fmt)
    stream = io.BytesIO(data)
    if fmt == 'docx':
        from docx import Document
        from docx.table import Table
        for item in Document(stream).iter_inner_content():
            if isinstance(item, Table):
                yield from rows(item)
            else:
                yield item.text
    elif fmt == 'xlsx':
        from openpyxl import load_workbook
        book = load_workbook(stream, read_only=True, data_only=True, keep_links=False)
        try:
            if len(book.worksheets) > 32:
                raise Refused('too_large')
            for sheet in book:
                if sheet.sheet_state != 'visible':
                    continue
                if (sheet.max_row or 0) > 10000 or (sheet.max_column or 0) > 128:
                    raise Refused('too_large')
                first = True
                for n, row in enumerate(sheet.values):
                    if n >= 10000 or len(row) > 128:
                        raise Refused('too_large')
                    if any(v is not None for v in row):
                        if first:
                            yield '工作表 · ' + sheet.title
                            first = False
                        values = list(row)
                        while values and values[-1] is None:
                            values.pop()
                        yield ' | '.join('' if v is None else str(v) for v in values)
        finally:
            book.close()
    elif fmt == 'pptx':
        from pptx import Presentation
        from pptx.enum.shapes import MSO_SHAPE_TYPE

        def shapes(items):
            for shape in items:
                if shape.shape_type == MSO_SHAPE_TYPE.GROUP:
                    yield from shapes(shape.shapes)
                elif shape.has_text_frame:
                    yield shape.text
                elif shape.has_table:
                    yield from rows(shape.table)
        slides = Presentation(stream).slides
        if len(slides) > 120:
            raise Refused('too_large')
        for number, slide in enumerate(slides, 1):
            lines = [s for s in shapes(slide.shapes) if s.strip()]
            if lines:
                yield '第 %d 张\n%s' % (number, '\n'.join(lines))


def extract(fmt, data):
    if not data or len(data) > INPUT_LIMIT:
        raise Refused('too_large')
    output = io.StringIO()
    for line in read_lines(fmt, data):
        if not line.strip():
            continue
        if output.tell():
            output.write('\n')
        output.write(NO_XML.sub('\ufffd', line.replace('\r\n', '\n').replace('\r', '\n')))
        if output.tell() > TEXT_LIMIT:
            return output.getvalue()[:TEXT_LIMIT], True
    if not output.tell():
        raise Refused('no_text')
    return output.getvalue(), False


def width(text):
    return sum(2 if unicodedata.east_asian_width(c) in 'FWA' else 1 for c in text)


def lines_for(text, span):
    part, used = [], 0
    for char in text:
        n = width(char)
        if used + n > span:
            yield ''.join(part)
            part, used = [], 0
        part.append(char)
        used += n
    if part:
        yield ''.join(part)


def blocks(body):
    lines = [s.rstrip().expandtabs(4) for s in body.splitlines() if s.strip()]
    i = 0
    while i < len(lines):
        line = lines[i]
        if re.match(r'^#{1,3}\s+\S', line):
            yield 'section', line.lstrip('#').strip()
        elif '|' in line and i + 1 < len(lines) and '|' in lines[i + 1]:
            start, group = i, []
            while i < len(lines) and '|' in lines[i]:
                cell_text = lines[i].strip().removeprefix('|').removesuffix('|')
                items = [s.strip() for s in cell_text.split('|')]
                divider = (i == start + 1 and len(items) == len(group[0]) and
                           all(re.fullmatch(r':?-{3,}:?', item) for item in items))
                if not divider:
                    group.append(items)
                i += 1
            if (2 <= len(group) <= 200 and 2 <= len(group[0]) <= 8 and
                    all(len(row) == len(group[0]) and max(map(width, row)) <= 48 for row in group)):
                yield 'table', group
            else:
                for original in lines[start:i]:
                    yield 'text', original
            continue
        else:
            yield 'text', line
        i += 1


def word(title, parts, output):
    from docx import Document
    from docx.oxml import OxmlElement
    from docx.oxml.ns import qn
    from docx.shared import Mm, Pt, RGBColor

    doc = Document()
    doc.core_properties.title, doc.core_properties.author = title, 'LightSpace'
    page = doc.sections[0]
    page.page_width, page.page_height = Mm(210), Mm(297)
    page.left_margin = page.right_margin = Mm(24)
    page.top_margin = page.bottom_margin = Mm(23)
    for style, size, color, bold in [('Normal', 12, INK, False), ('Title', 23, NAVY, True),
                                     ('Heading 1', 15, TEAL, True), ('Header', 10, TEAL, False),
                                     ('Footer', 10, NAVY, False)]:
        s = doc.styles[style]
        s.font.name, s.font.size, s.font.bold = 'Times New Roman', Pt(size), bold
        s.font.color.rgb = RGBColor.from_string(color)
        fonts = s.element.get_or_add_rPr().rFonts
        for a in list(fonts.attrib):
            if a.lower().endswith('theme'):
                del fonts.attrib[a]
        fonts.set(qn('w:eastAsia'), FONT)
        s.paragraph_format.space_after = Pt(7)
        s.paragraph_format.line_spacing = 1.3
    page.header.paragraphs[0].text = '轻境    /    实验记录'
    footer = page.footer.paragraphs[0]
    footer.alignment = 2
    field = OxmlElement('w:fldSimple')
    field.set(qn('w:instr'), 'PAGE')
    footer._p.append(field)
    doc.add_heading(title, level=0)
    for kind, value in parts:
        if kind == 'section':
            doc.add_heading(value, level=1)
        elif kind == 'text':
            doc.add_paragraph(value)
        else:
            table = doc.add_table(rows=0, cols=len(value[0]))
            table.autofit = False
            for i, record in enumerate(value):
                row = table.add_row()
                if not i:
                    row._tr.get_or_add_trPr().append(OxmlElement('w:tblHeader'))
                for cell, content in zip(row.cells, record):
                    bg = OxmlElement('w:shd')
                    bg.set(qn('w:fill'), NAVY if not i else (LIGHT if i % 2 else 'F5F8FA'))
                    cell._tc.get_or_add_tcPr().append(bg)
                    p = cell.paragraphs[0]
                    p.paragraph_format.keep_with_next = not i
                    p.paragraph_format.space_before = p.paragraph_format.space_after = Pt(4)
                    if re.fullmatch(r'-?[0-9.]+%?', content):
                        p.alignment = 2
                    run = p.add_run(content)
                    run.bold = not i
                    run.font.size = Pt(11)
                    run.font.color.rgb = RGBColor.from_string('FFFFFF' if not i else INK)
    doc.save(output)


def spreadsheet(title, parts, output):
    import xlsxwriter
    book = xlsxwriter.Workbook(output, {'in_memory': True, 'strings_to_urls': False,
                                        'strings_to_formulas': False})
    book.set_properties({'title': title, 'author': 'LightSpace'})
    sheet = book.add_worksheet('实验记录')
    sheet.hide_gridlines(2)
    sheet.freeze_panes(1, 0)
    cols = max([len(v[0]) for k, v in parts if k == 'table'] + [4])
    sheet.set_column(0, cols - 1, 22)

    def style(fill, color=INK, bold=False, size=11):
        return book.add_format({'font_name': FONT, 'font_size': size, 'bold': bold,
                                'bg_color': '#' + fill, 'font_color': '#' + color,
                                'valign': 'vcenter', 'text_wrap': True})
    head = style(NAVY, 'FFFFFF', True, 16)
    section = style(LIGHT, TEAL, True, 12)
    body = style('FFFFFF')
    row_head = style(TEAL, 'FFFFFF', True)
    alternate = style('F1F6F9')

    def full_row(n, text, fmt, span, line):
        height = line * max(1, math.ceil(width(text) / span)) + 10
        if height > 400:
            raise Refused('layout')
        sheet.set_row(n, height)
        sheet.merge_range(n, 0, n, cols - 1, '', fmt)
        sheet.write_string(n, 0, text, fmt)

    full_row(0, title, head, cols * 12, 30)
    n = 1
    for kind, block in parts:
        if kind != 'table':
            for text in lines_for(block, cols * 160):
                full_row(n, text, section if kind == 'section' else body, cols * 16, 22)
                n += 1
            continue
        for i, values in enumerate(block):
            sheet.set_row(n, 10 + 21 * math.ceil(max(1, max(map(width, values))) / 16))
            fmt = row_head if i == 0 else (alternate if i % 2 else body)
            for col, value in enumerate(values):
                if i and re.fullmatch(r'-?(?:0|[1-9]\d*)(?:\.\d+)?', value) and len(value) <= 14:
                    sheet.write_number(n, col, float(value), fmt)
                else:
                    sheet.write_string(n, col, value, fmt)
            n += 1
    sheet.set_landscape()
    sheet.fit_to_pages(1, 0)
    sheet.print_area(0, 0, n - 1, cols - 1)
    book.close()


def deck(title, parts, output):
    from pptx import Presentation
    from pptx.dml.color import RGBColor
    from pptx.util import Inches, Pt
    from pptx.enum.text import MSO_ANCHOR

    pres = Presentation()
    pres.slide_width, pres.slide_height = Inches(13.333), Inches(7.5)
    pres.core_properties.title, pres.core_properties.author = title, 'LightSpace'
    slide, y, section = None, 0, ''

    def write(frame, text, size, color, bold=False):
        frame.clear()
        frame.word_wrap = True
        frame.margin_left = frame.margin_right = Inches(0.04)
        frame.margin_top = frame.margin_bottom = Inches(0.01)
        frame.vertical_anchor = MSO_ANCHOR.MIDDLE
        p = frame.paragraphs[0]
        p.line_spacing = 1.05
        p.text = text
        p.font.name, p.font.size, p.font.bold = FONT, Pt(size), bold
        p.font.color.rgb = RGBColor.from_string(color)

    def label(x, top, w, h, text, size, color, bold=False):
        box = slide.shapes.add_textbox(*map(Inches, (x, top, w, h)))
        write(box.text_frame, text, size, color, bold)

    def new():
        nonlocal slide, y
        if len(pres.slides) >= 40:
            raise Refused('layout')
        slide = pres.slides.add_slide(pres.slide_layouts[6])
        slide.background.fill.solid()
        slide.background.fill.fore_color.rgb = RGBColor.from_string('F8FBFC')
        caption = title if section else '轻境    /    实验记录'
        # Fit a full 72-character Chinese title without shortening it.
        label(.75, .37, 11, .4, caption, 10 if width(caption) > 94 else 14, TEAL, True)
        label(12, .37, .8, .4, '%02d' % len(pres.slides), 14, TEAL)
        heading = section or title
        if width(heading) > 144:
            raise Refused('layout')
        h = 1.22 if width(heading) > 48 else .73
        label(.75, .9, 11.92, h, heading, 20 if width(heading) > 92 else 28, NAVY, True)
        y = 1.18 + h

    for kind, value in parts:
        if kind == 'section':
            section = value
            new()
            continue
        if slide is None:
            new()
        if kind == 'table':
            columns = len(value[0])
            span = int(100 / columns)
            if max(width(x) for row in value for x in row) <= span:
                start = 1
                while start < len(value):
                    if 7 - y < 1.16:
                        new()
                    count = max(1, int((7 - y) / .57) - 1)
                    batch = [value[0]] + value[start:start + count]
                    height = .57 * len(batch)
                    table = slide.shapes.add_table(len(batch), columns, *map(Inches, (.76, y, 11.8, height))).table
                    for i, record in enumerate(batch):
                        for c, content in enumerate(record):
                            cell = table.cell(i, c)
                            cell.fill.solid()
                            color = NAVY if not i else (LIGHT if i % 2 else 'FFFFFF')
                            cell.fill.fore_color.rgb = RGBColor.from_string(color)
                            cell.margin_top = cell.margin_bottom = Inches(.02)
                            write(cell.text_frame, content, 14, 'FFFFFF' if not i else INK, not i)
                    start += count
                    y += height + .18
                continue
        lines = [' | '.join(row) for row in value] if kind == 'table' else [value]
        for line in lines:
            for segment in lines_for(line, 68):
                if y + .54 > 7:
                    new()
                label(.77, y, 11.86, .54, segment, 19, INK)
                y += .54
            y += .08
    pres.save(output)


def pdf_report(title, parts, output):
    from reportlab.lib.colors import HexColor
    from reportlab.pdfbase import pdfmetrics
    from reportlab.pdfbase.ttfonts import TTFont
    from reportlab.pdfgen.canvas import Canvas
    # Embed a subset. No dependence on installed fonts or viewer CMap packs.
    font = 'LightSpaceSC'
    pdfmetrics.registerFont(TTFont(font, str(Path(__file__).parent / 'fonts' / 'NotoSansSC.ttf')))
    pdf = Canvas(output, pagesize=(595, 842), pageCompression=1)
    pdf.setTitle(title)
    pdf.setAuthor('LightSpace')
    y = None

    def draw(x, top, text, size, color):
        pdf.setFillColor(HexColor('#' + color))
        pdf.setStrokeColor(HexColor('#' + color))
        pdf.setLineWidth(size * (0.04 if size >= 15 else 0.028))
        pdf.setLineJoin(1)
        pdf.setFont(font, size)
        pdf.drawString(x, top, text, mode=2)

    def page():
        nonlocal y
        if y is not None:
            pdf.showPage()
        if pdf.getPageNumber() > 80:
            raise Refused('layout')
        draw(54, 794, '轻境    /    实验记录', 10, TEAL)
        draw(518, 794, '%02d' % pdf.getPageNumber(), 10, TEAL)
        pdf.setStrokeColor(HexColor('#B5D7D2'))
        pdf.setLineWidth(.7)
        pdf.line(54, 781, 541, 781)
        y = 739

    def wrap(text, size, space):
        buf, length = [], 0
        for char in text:
            w = pdfmetrics.stringWidth(char, font, size)
            if buf and w + length > space:
                yield ''.join(buf)
                buf, length = [], 0
            buf.append(char)
            length += w
        if buf:
            yield ''.join(buf)

    def text_lines(content, size, color, step):
        nonlocal y
        for row in wrap(content, size, 487):
            if y < 54:
                page()
            draw(54, y, row, size, color)
            y -= step
        y -= 7

    page()
    text_lines(title, 23, NAVY, 34)
    for kind, value in parts:
        if kind == 'section':
            y -= 10
            if y < 125:
                page()
            text_lines(value, 15, TEAL, 23)
        elif kind == 'table':
            col = 487 / len(value[0])

            def band(n):
                nonlocal y
                cells = [list(wrap(item, 10, col - 14)) for item in value[n]]
                height = 12 + 16 * max(1, max(map(len, cells)))
                if y - height < 43:
                    page()
                    if n:
                        band(0)
                pdf.setFillColor(HexColor('#' + (NAVY if n == 0 else LIGHT if n % 2 else 'F6F8FA')))
                pdf.rect(54, y - height + 9, 487, height, fill=1, stroke=0)
                for c, cell in enumerate(cells):
                    for j, line in enumerate(cell):
                        draw(61 + c * col, y - 8 - j * 16, line, 10, INK if n else 'FFFFFF')
                y -= height

            if y < 110:
                page()
            for i in range(len(value)):
                band(i)
            y -= 14
        else:
            text_lines(value, 11.5, INK, 20)
    pdf.save()


def report(fmt, request):
    title, body = request['title'].strip(), request['text'].strip()
    if (not title or len(title) > 72 or '\n' in title or '\r' in title or not body
            or len(body) > 24000 or len(body.splitlines()) > 800 or NO_XML.search(title + body)):
        raise Refused('format')
    stream = io.BytesIO()
    {'docx': word, 'xlsx': spreadsheet, 'pptx': deck, 'pdf': pdf_report}[fmt](
        title, list(blocks(body)), stream)
    data = stream.getvalue()
    if len(data) > FILE_LIMIT:
        raise Refused('too_large')
    return data


def main():
    logging.disable(logging.CRITICAL)
    action, fmt = sys.argv[1:]
    raw = sys.stdin.buffer.read(7 * 1024 * 1024 + 1)
    if action == 'read':
        data = base64.b64decode(raw, validate=True)
    elif action == 'report':
        data = report(fmt, json.loads(raw))
    else:
        raise Refused('format')
    preview, truncated = extract(fmt, data)
    result = {'ok': True, 'preview': preview, 'truncated': truncated}
    if action == 'report':
        result['data'] = base64.b64encode(data).decode('ascii')
    return result


if __name__ == '__main__':
    try:
        response = main()
    except Refused as exc:
        response = {'ok': False, 'error': str(exc)}
    except MemoryError:
        response = {'ok': False, 'error': 'too_large'}
    except Exception:
        response = {'ok': False, 'error': 'format'}
    print(json.dumps(response, ensure_ascii=True, separators=(',', ':')))
