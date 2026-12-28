# 只整理已有的 Ping 统计，不连接设备。
# 优先使用标准输入。留空时改读本次实验材料的正文。
import re
import sys
from pathlib import Path

text = sys.stdin.read().strip()
if not text and Path('material.txt').is_file():
    text = Path('material.txt').read_text('utf-8')
if not text:
    sys.exit('请在标准输入粘贴 Ping 统计，或导入一份文本记录。')

count = r'(\d{1,8})'
n = r'(\d{1,8}(?:\.\d{1,6})?)'
rows = []
sending = None


def add(source, sent, received):
    sent, received = int(sent), int(received)
    if not 0 <= received <= sent or sent == 0:
        sys.exit('统计中的收发数量矛盾，请核对记录。')
    loss = f'{(sent-received)*100/sent:.1f}%'
    rows.append([source, sent, received, loss, '—', '—', '—'])


for raw in text.splitlines():
    line = raw.strip().lower()
    if not line:
        continue
    pc = re.search(r'(?:sent|已发送)\s*=\s*' + count +
                   r'\s*[,，]\s*(?:received|已接收)\s*=\s*' + count, line)
    ios = re.search(r'success rate is\s+\d+\s+percent\s*\(' + count + '/' + count + r'\)', line)
    tx = re.match(count + r'\s+packet(?:\(s\)|s)?\s+transmitted\b', line)
    rx = re.search(count + r'\s+packet(?:\(s\)|s)?\s+received\b', line)
    if pc:
        add('PC', pc[1], pc[2])
    elif ios:
        add('IOS', ios[2], ios[1])
    elif tx:
        sending = tx[1]
    if rx and sending:
        add('VRP', sending, rx[1])
        sending = None

    trip = re.search(r'min/avg/max\s*=\s*' + n + '/' + n + '/' + n + r'\s*ms', line)
    pc_time = re.search(r'(?:minimum|最短|最小)\s*=\s*' + n + r'\s*ms\s*[,，]\s*' +
                        r'(?:maximum|最长|最大)\s*=\s*' + n + r'\s*ms\s*[,，]\s*' +
                        r'(?:average|平均)\s*=\s*' + n + r'\s*ms', line)
    if rows and rows[-1][2] and (trip or pc_time):
        values = trip.groups() if trip else (pc_time[1], pc_time[3], pc_time[2])
        if float(values[0]) <= float(values[1]) <= float(values[2]):
            rows[-1][4:] = values

if not rows:
    sys.exit('未识别收发统计。请保留含发送数和接收数的完整摘要。')
if len(rows) > 150:
    sys.exit('记录超过 150 组，请分批处理。')
print('# 连通性记录汇总')
if text.startswith('【模拟记录】'):
    print('数据为内置模拟示例。')
print('格式 | 发送 | 收到 | 丢包率 | 最小(ms) | 平均(ms) | 最大(ms)')
for row in rows:
    print(' | '.join(map(str, row)))
print('# 统计说明')
print('共识别', len(rows), '组。丢包率按收发数计算，缺失的时延用横线标记。')
