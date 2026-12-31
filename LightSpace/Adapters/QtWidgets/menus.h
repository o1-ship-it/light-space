// Optional Qt menu commands. No free-form action, raw key or desktop target.
// Included only by the task-local Qt generic plugin.
#pragma once
#include <QAction>
#include <QMenu>
#include <QMenuBar>
#include <QWidgetAction>
#include <QMdiArea>
#include <QMdiSubWindow>
#include <QTabWidget>
#include <QStackedWidget>
#include <QJsonDocument>
#include <QJsonObject>
#include <QJsonArray>
#include <QElapsedTimer>
#include <QPointer>
#include <QSet>
#include <QHash>
#include <QList>
#include <QUuid>

namespace {

// Keep the inspected document, stack and focused child as local
// identities only. QWidget::focusWidget works for an inactive top-level
// window without giving it system focus.
struct QtDocument {
    // A single ampersand is a mnemonic. Escaped pairs display a literal
    // ampersand. Detect ambiguity based on what a person actually sees.
    static QString captionOf(const QString &label)
    {
        QString result;
        for (int i=0;i<label.size();i++) {
            if (label.at(i)=='&') {
                if (i+1>=label.size() || label.at(i+1)!='&') continue;
                i++;
            }
            result.append(label.at(i));
        }
        return result.trimmed();
    }


    QList<QPointer<QWidget>> nodes;
    QPointer<QWidget> focus;
    bool hadFocus=false;
    QString file;
    bool read(QWidget *top)
    {
        file=top->windowFilePath();
        focus=top->focusWidget();
        hadFocus=!focus.isNull();
        for (auto *stack : top->findChildren<QStackedWidget *>()) {
            if (stack->window()!=top || !stack->isVisibleTo(top)) continue;
            if (!stack->currentWidget()) return false;
            nodes.append(stack);
            nodes.append(stack->currentWidget());
        }
        for (auto *tab : top->findChildren<QTabWidget *>()) {
            if (tab->window()!=top || !tab->isVisibleTo(top)) continue;
            if (!tab->currentWidget()) return false;
            nodes.append(tab);
            nodes.append(tab->currentWidget());
        }
        for (auto *mdi : top->findChildren<QMdiArea *>()) {
            if (mdi->window()!=top || !mdi->isVisibleTo(top)) continue;
            if (!mdi->activeSubWindow()) return false;
            nodes.append(mdi);
            nodes.append(mdi->activeSubWindow());
        }
        return nodes.size()<=512;
    }
    bool same(const QtDocument &other) const
    {
        return file==other.file && hadFocus==other.hadFocus && (!hadFocus || (focus && focus==other.focus)) &&
            nodes==other.nodes;
    }
};

struct QtEntry {
    QPointer<QWidget> top;
    QPointer<QMenuBar> bar;
    QList<QPointer<QAction>> path;
    QtDocument context;
    bool active=false;
    WId handle=0;
    QString label, title, hint;
    bool checked=false;
    QByteArray key;

    bool matches(const QtEntry &current) const
    {
        return top && bar && top==current.top && bar==current.bar &&
            handle && handle==current.handle && active==current.active && context.same(current.context) &&
            path==current.path && label==current.label && title==current.title &&
            hint==current.hint && checked==current.checked;
    }
};

// Read installed actions on the sole visible menu bar. Never open a menu,
// run aboutToShow handlers, retrieve arbitrary object properties or accept
// an action name/index from the client. A shortcut is a hint only.
class QtMenuScan {
    QSet<QMenu *> seen;
    QList<QtEntry> items;
    QHash<QAction *,int> uses;
    QHash<QString,int> names;
    int count=0;

    static bool safeLabel(const QString &text)
    {
        if (text.isEmpty() || text.size()>240) return false;
        for (const QChar c : text)
            if (c.category()==QChar::Other_Control || c.category()==QChar::Other_Format ||
                c.category()==QChar::Separator_Line || c.category()==QChar::Separator_Paragraph) return false;
        return true;
    }

    static bool attachedHere(QAction *action,QWidget *top)
    {
#if QT_VERSION >= QT_VERSION_CHECK(6,0,0)
        const auto owners=action->associatedObjects();
#else
        const auto owners=action->associatedWidgets();
#endif
        if (owners.isEmpty()) return false;
        for (auto *owner : owners) {
            auto *widget=qobject_cast<QWidget *>(owner);
            if (!widget) return false;
            auto *root=widget->window();
            while (root && qobject_cast<QMenu *>(root)) {
                auto *parent=root->parentWidget();
                root=parent ? parent->window() : nullptr;
            }
            if (root!=top) return false;
        }
        return true;
    }

    bool visit(QWidget *owner,const QtEntry &parent)
    {
        if (parent.path.size()>=8) return false;
        for (auto *action : owner->actions()) {
            if (!action || ++count>640) return false;
            if (!action->isEnabled() || !action->isVisible() || action->isSeparator() ||
                action->thread()!=owner->thread() || qobject_cast<QWidgetAction *>(action)) continue;
            QtEntry entry=parent;
            entry.path.append(QPointer<QAction>(action));
            QString caption=QtDocument::captionOf(action->text());
            entry.label=parent.label.isEmpty() ? caption : parent.label+QStringLiteral("  \u203a  ")+caption;
            if (!safeLabel(caption) || !safeLabel(entry.label)) continue;
            if (auto *menu=action->menu()) {
                if (seen.contains(menu)) return false;
                seen.insert(menu);
                if (menu->isEnabled() && !visit(menu,entry)) return false;
            } else {
                ++names[entry.label.toCaseFolded()];
                if (!attachedHere(action,entry.top)) continue;
                entry.hint=action->shortcut().toString(QKeySequence::PortableText);
                if (entry.hint.size()>72 || !safeLabel(entry.hint)) entry.hint.clear();
                entry.checked=action->isChecked();
                ++uses[action];
                items.append(entry);
            }
        }
        return true;
    }

public:
    QList<QtEntry> read(QWidget *top)
    {
        if (!top || !top->isEnabled() || QApplication::activePopupWidget() ||
            (QApplication::activeModalWidget() && QApplication::activeModalWidget()!=top)) return {};
        QtEntry base;
        base.top=top;
        base.title=top->windowTitle();
        base.handle=top->internalWinId();
        auto *active=QApplication::activeWindow();
        if (active && active!=top) return {};
        base.active=active==top;
        if (!base.context.read(top)) return {};
        const auto bars=top->findChildren<QMenuBar *>();
        for (auto *bar : bars) {
            if (bar->window()!=top || !bar->isVisibleTo(top) || !bar->isEnabled() || bar->isNativeMenuBar()) continue;
            if (base.bar) return {};
            base.bar=bar;
        }
        if (!base.bar || !visit(base.bar,base)) return {};
        QList<QtEntry> result;
        for (const auto &item : items) {
            if (uses.value(item.path.last())==1 && names.value(item.label.toCaseFolded())==1) result.append(item);
            if (result.size()>=192) break;
        }
        return result;
    }
};

class QtMenuBook {
    QList<QtEntry> list;
    QElapsedTimer age;
public:
    QByteArray enumerate(QWidget *top)
    {
        list=QtMenuScan().read(top);
        age.start();
        QJsonArray rows;
        for (auto &item : list) {
            item.key=QUuid::createUuid().toRfc4122().toHex();
            QJsonObject row;
            row.insert(QStringLiteral("ticket"),QString::fromLatin1(item.key));
            row.insert(QStringLiteral("label"),item.label);
            row.insert(QStringLiteral("hint"),item.hint);
            row.insert(QStringLiteral("checked"),item.checked);
            rows.append(row);
        }
        QJsonObject result;
        result.insert(QStringLiteral("items"),rows);
        return QJsonDocument(result).toJson(QJsonDocument::Compact);
    }

    bool take(const QByteArray &key,QtEntry &target)
    {
        if (key.size()!=32 || !age.isValid() || age.elapsed()>60000) return false;
        for (const auto &candidate : list)
            if (candidate.key==key) { target=candidate; break; }
        list.clear();
        age.invalidate();
        return target.top && target.bar && !target.path.isEmpty() && target.path.last();
    }

    static bool valid(const QtEntry &target)
    {
        if (!target.top || !target.bar || target.path.isEmpty() || !target.path.last()) return false;
        const auto current=QtMenuScan().read(target.top);
        for (const auto &other : current) if (target.matches(other)) return true;
        return false;
    }
};

} // namespace
