// Approved operations on a visible plain single-line editor. The model
// cannot supply Qt property names, HWNDs, keyboard messages or shortcuts.
#pragma once
#include <QCryptographicHash>

namespace {
struct QtEdit {
    QPointer<QWidget> top;
    QPointer<QLineEdit> field;
    QtDocument document;
    QRect area;
    QString label,title;
    int first=0,last=0,length=0;
    QByteArray key,digest;
    QElapsedTimer age;

    static bool boundary(const QString &s,int i)
    {
        return i>=0 && i<=s.size() && (i==s.size() || !s.at(i).isLowSurrogate());
    }

    static QString clip(const QString &s,int limit)
    {
        if (s.size()<=limit) return s;
        return s.left(boundary(s,limit) ? limit : limit-1);
    }

    static bool plain(QLineEdit *f,QWidget *w)
    {
        if (!w || !f || !w->isEnabled() || !ownsInteraction(w) || f->window()!=w ||
            !f->isEnabled() || !f->isVisibleTo(w) || f->isReadOnly() ||
            f->echoMode()!=QLineEdit::Normal || !f->inputMask().isEmpty() ||
            !w->mask().isEmpty()) return false;
        const QRect bounds(f->mapTo(w,QPoint()),f->size());
        if (!w->rect().contains(bounds) || bounds.width()<6 || bounds.height()<6 ||
            w->childAt(bounds.center())!=f) return false;
        for (auto *node=static_cast<QWidget *>(f);node!=w;node=node->parentWidget()) {
            if (!node || node->isWindow() || !node->mask().isEmpty() ||
                qobject_cast<QComboBox *>(node) || qobject_cast<QAbstractSpinBox *>(node) ||
                (node->inputMethodHints() & (Qt::ImhHiddenText|Qt::ImhSensitiveData)) ||
                !QRect(node->mapTo(w,QPoint()),node->size()).contains(bounds)) return false;
        }
        return true;
    }

    bool scan(QLineEdit *f,QWidget *w,QString &text)
    {
        if (!plain(f,w) || !document.read(w)) return false;
        text=f->text();
        if (text.size()>32000 || f->displayText()!=text || text.toUtf8().contains('\0') ||
            !plain(f,w)) return false;
        top=w;
        title=w->windowTitle();
        field=f;
        label=clip(f->accessibleName().trimmed(),120);
        const qreal scale=w->devicePixelRatioF();
        if (!std::isfinite(scale) || scale<=0) return false;
        QPoint pos=f->mapTo(w,QPoint());
        area=QRect(qRound(pos.x()*scale),qRound(pos.y()*scale),
            qRound(f->width()*scale),qRound(f->height()*scale));
        first=f->selectionStart();
        if (first<0) first=last=f->cursorPosition();
        else last=first+f->selectedText().size();
        length=text.size();
        digest=QCryptographicHash::hash(text.toUtf8(),QCryptographicHash::Sha256);
        return first<=last && boundary(text,first) && boundary(text,last) &&
            (f->cursorPosition()==first || f->cursorPosition()==last);
    }

    bool valid(QString &text) const
    {
        QtEdit now;
        return age.isValid() && age.elapsed()<=60000 && field && top &&
            now.scan(field,top,text) && now.title==title && now.label==label &&
            now.area==area && now.first==first && now.last==last &&
            now.length==length && now.digest==digest && document.same(now.document);
    }
};

class QtEditBook {
    QList<QtEdit> list;
public:
    QByteArray enumerate(QWidget *top)
    {
        list.clear();
        QJsonArray items;
        const auto fields=top->findChildren<QLineEdit *>();
        if (fields.size()>256) return "stale";
        for (auto *f : fields) {
            QtEdit row;
            QString text;
            if (!row.scan(f,top,text)) continue;
            row.age.start();
            row.key=QUuid::createUuid().toRfc4122().toHex();
            QJsonObject item;
            item.insert(QStringLiteral("ticket"),QString::fromLatin1(row.key));
            item.insert(QStringLiteral("name"),row.label);
            item.insert(QStringLiteral("preview"),QtEdit::clip(text,200));
            item.insert(QStringLiteral("x"),row.area.x());
            item.insert(QStringLiteral("y"),row.area.y());
            item.insert(QStringLiteral("width"),row.area.width());
            item.insert(QStringLiteral("height"),row.area.height());
            item.insert(QStringLiteral("length"),row.length);
            item.insert(QStringLiteral("selection_start"),row.first);
            item.insert(QStringLiteral("selection_end"),row.last);
            list.append(row);
            items.append(item);
            if (list.size()>=48) break;
        }
        QJsonObject result;
        result.insert(QStringLiteral("items"),items);
        return QJsonDocument(result).toJson(QJsonDocument::Compact);
    }

    bool take(const QByteArray &id,QtEdit &row)
    {
        for (const auto &entry : list) if (id==entry.key) { row=entry; break; }
        list.clear();
        return row.top && row.field && row.key==id;
    }
};

struct QtEditRequest {
    QtEdit row;
    QByteArray key;
    QString insert;

    bool prepare(const QList<QByteArray> &parts,QtEditBook &book)
    {
        if (parts.size()!=5 || !book.take(parts[1],row)) return false;
        key=parts[3];
        if (key=="insert_text") {
            const auto raw=QByteArray::fromBase64(parts[4]);
            insert=QString::fromUtf8(raw);
            if (insert.isEmpty() || insert.size()>2000 || insert.toUtf8().toBase64()!=parts[4] ||
                row.length+insert.size()-(row.last-row.first)>32000) return false;
            for (const auto c : insert)
                if (c.category()==QChar::Other_Control || c.category()==QChar::Other_Format ||
                    c.category()==QChar::Separator_Line || c.category()==QChar::Separator_Paragraph) return false;
        } else if (!parts[4].isEmpty() || (key!="home" && key!="end" && key!="ctrl+home" &&
            key!="ctrl+end" && key!="shift+home" && key!="shift+end" && key!="ctrl+a")) return false;
        QString old;
        return row.valid(old) && (insert.isEmpty() ||
            row.length+insert.size()-(row.last-row.first)<=row.field->maxLength());
    }

    bool apply(const QString &before)
    {
        QString expected=before;
        int a=0,b=0;
        if (key=="insert_text") {
            expected.replace(row.first,row.last-row.first,insert);
            a=b=row.first+insert.size();
            row.field->insert(insert);
        } else {
            if (key=="ctrl+a") b=row.length;
            else if (key=="end" || key=="ctrl+end") a=b=row.length;
            else if (key=="shift+home") b=row.last;
            else if (key=="shift+end") { a=row.first; b=row.length; }
            else if (key!="home" && key!="ctrl+home") return false;
            if (a==b) row.field->setCursorPosition(a);
            else row.field->setSelection(a,b-a);
        }
        QtEdit after;
        QString text;
        return row.field && row.top && after.scan(row.field,row.top,text) && text==expected &&
            after.first==a && after.last==b;
    }
};
}
