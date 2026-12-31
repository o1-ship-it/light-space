// A local proof for the separately approved "press" tool. Does not expose
// an operation for arbitrary widgets, coordinates or user-entered commands.
#pragma once
#include <QAbstractButton>
#include <QAccessible>
#include <QToolButton>

namespace {
struct QtButton {
    QPointer<QWidget> top;
    QPointer<QAbstractButton> button;
    QPointer<QAction> command;
    QtDocument document;
    bool hadCommand=false;

    void bindCommand(QAbstractButton *b)
    {
        if (auto *tool=qobject_cast<QToolButton *>(b)) command=tool->defaultAction();
        hadCommand=!command.isNull();
    }

    bool sameContext(const QtButton &now) const
    {
        return document.same(now.document) && hadCommand==now.hadCommand &&
            (!hadCommand || (command && command==now.command && command->isEnabled() && command->isVisible()));
    }
    QRect location;
    QPoint pixel;
    QString label,title;
    bool checked=false;
    QByteArray key;
    QElapsedTimer age;

    static bool describe(QAbstractButton *b,QString &name)
    {
        if (!b || !b->isEnabled() || !b->isCheckable() || b->isDown() || b->autoRepeat()) return false;
        auto *info=QAccessible::queryAccessibleInterface(b);
        if (!info || !info->isValid() || info->object()!=b) return false;
        auto state=info->state();
        if (state.passwordEdit || state.invisible || state.disabled || state.offscreen ||
            state.checkStateMixed || state.pressed) return false;
        name=info->text(QAccessible::Name).trimmed();
        return !name.isEmpty() && name.size()<120;
    }

    bool scan(QWidget *w, const QPoint &pt)
    {
        if (!w || !w->isEnabled() || !ownsInteraction(w) || !w->mask().isEmpty()) return false;
        const qreal scale=w->devicePixelRatioF();
        if (!std::isfinite(scale) || scale<=0) return false;
        const qreal x=pt.x()/scale, y=pt.y()/scale;
        auto *target=qobject_cast<QAbstractButton *>(w->childAt(int(std::floor(x)),int(std::floor(y))));
        if (!target || target->window()!=w || !target->isVisibleTo(w) ||
            target!=w->childAt(qRound(x),qRound(y)) || !target->mask().isEmpty()) return false;
        if (!describe(target,label) || !document.read(w)) return false;
        bindCommand(target);
        const auto candidates=w->findChildren<QAbstractButton *>();
        if (candidates.size()>1024) return false;
        for (auto *other : candidates) {
            if (other==target || !other->isVisibleTo(w) || other->window()!=w || !other->isCheckable()) continue;
            QString name;
            if (describe(other,name) && name.toCaseFolded()==label.toCaseFolded()) return false;
        }
        top=w;
        title=w->windowTitle();
        button=target;
        checked=target->isChecked();
        pixel=pt;
        location=QRect(target->mapTo(w,QPoint()),target->size());
        return w->rect().contains(location) && location.contains(qRound(x),qRound(y));
    }

    QByteArray issue(const QByteArray &selection)
    {
        key=QUuid::createUuid().toRfc4122().toHex();
        QJsonObject row;
        row.insert(QStringLiteral("selection"),QString::fromLatin1(selection));
        row.insert(QStringLiteral("ticket"),QString::fromLatin1(key));
        row.insert(QStringLiteral("label"),label);
        row.insert(QStringLiteral("checked"),checked);
        return QJsonDocument(row).toJson(QJsonDocument::Compact);
    }

    bool valid() const
    {
        QtButton current;
        return top && button && age.isValid() && age.elapsed()<=30000 && current.scan(top,pixel) &&
            current.button==button && sameContext(current) && current.title==title && current.checked==checked &&
            current.location==location && current.label==label;
    }
};

// A replacement with a recycled UIA runtime ID must not inherit the
// inspection. Only the broker sees the random selection ID, never a pointer.
class QtToolBook {
    QList<QtButton> controls;
    QByteArray selection;
public:
    QByteArray pin(QWidget *top)
    {
        controls.clear();
        selection.clear();
        if (!ownsInteraction(top) || !top->isEnabled()) return "stale";
        QtDocument current;
        if (!current.read(top)) return "stale";
        auto buttons=top->findChildren<QAbstractButton *>();
        if (buttons.size()>1024) return "stale";
        for (auto *button:buttons) {
            if (button->window()!=top || !button->isVisibleTo(top) || !button->isCheckable()) continue;
            QtButton item;
            if (!QtButton::describe(button,item.label)) continue;
            item.top=top;
            item.title=top->windowTitle();
            item.button=button;
            item.document=current;
            item.bindCommand(button);
            item.checked=button->isChecked();
            item.location=QRect(button->mapTo(top,QPoint()),button->size());
            item.age.start();
            controls.append(item);
        }
        selection=QUuid::createUuid().toRfc4122().toHex();
        return selection;
    }

    QByteArray issue(QWidget *w,const QPoint &spot,QtButton &tool)
    {
        tool=QtButton();
        QtButton fresh;
        if (selection.isEmpty() || !fresh.scan(w,spot)) return "stale";
        QByteArray result("stale");
        for (const auto &listed : controls) {
            if (listed.button!=fresh.button || !listed.sameContext(fresh) || listed.top!=w || listed.title!=fresh.title ||
                listed.label!=fresh.label || listed.location!=fresh.location || listed.checked!=fresh.checked ||
                !listed.age.isValid() || listed.age.elapsed()>30000) continue;
            tool=listed;
            tool.pixel=spot;
            result=tool.issue(selection);
            break;
        }
        controls.clear();
        selection.clear();
        return result;
    }
};
}
