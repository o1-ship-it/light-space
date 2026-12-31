// Semantic page selection for QTabWidget. The broker may present the names
// and current state. Only this GUI thread knows the widget, index and page.
#pragma once
#include <QTabBar>
#include <QTabWidget>

namespace {
struct QtPage {
    QPointer<QWidget> top,original,target;
    QPointer<QTabWidget> tabs;
    QPointer<QTabBar> bar;
    int index=-1,active=-1,count=0;
    QString title,label,tip,pageTitle;
    QtDocument document;
    QRect area;
    QByteArray key;
    QElapsedTimer age;

    bool describe(QWidget *owner,QTabWidget *group,int n)
    {
        if (!owner || !owner->isEnabled() || !ownsInteraction(owner) || !group ||
            group->window()!=owner || !group->isEnabled() || !group->isVisibleTo(owner) ||
            !group->currentWidget() || !group->currentWidget()->isVisibleTo(owner) ||
            n<0 || n>=group->count() || !group->widget(n) || !group->isTabEnabled(n)) return false;
        auto *strip=group->tabBar();
        if (!strip || !strip->isEnabled() || !strip->isVisibleTo(owner) ||
            strip->window()!=owner || strip->count()!=group->count() ||
            strip->currentIndex()!=group->currentIndex()) return false;
        const auto box=strip->tabRect(n);
        if (box.isEmpty() || !strip->rect().contains(box) || strip->tabAt(box.center())!=n) return false;
        const QRect logical(strip->mapTo(owner,box.topLeft()),box.size());
        if (!owner->rect().contains(logical) || owner->childAt(logical.center())!=strip) return false;
        const qreal d=owner->devicePixelRatioF();
        if (!std::isfinite(d) || d<=0 || d>16) return false;
        const QString text=QtDocument::captionOf(strip->tabText(n));
        if (text.isEmpty() || text.size()>120) return false;
        // Ordinals are not document names. Decline ambiguous visible labels
        // even when they belong to different tab groups or differ by mnemonic.
        int matches=0,total=0;
        const auto groups=owner->findChildren<QTabWidget *>();
        if (groups.size()>128) return false;
        for (auto *other:groups) {
            if (other->window()!=owner || !other->isVisibleTo(owner)) continue;
            if (other->count()>256-total) return false;
            total+=other->count();
            for (int j=0;j<other->count();++j)
                if (QtDocument::captionOf(other->tabText(j)).compare(text,Qt::CaseInsensitive)==0 && ++matches>1)
                    return false;
        }
        if (matches!=1 || !document.read(owner)) return false;
        for (const QChar c:text)
            if (c.category()==QChar::Other_Control || c.category()==QChar::Other_Format ||
                c.category()==QChar::Separator_Line || c.category()==QChar::Separator_Paragraph) return false;
        area=QRect(qRound(logical.x()*d),qRound(logical.y()*d),
                   qRound(logical.width()*d),qRound(logical.height()*d));
        title=owner->windowTitle();
        label=text;
        top=owner;
        tabs=group;
        bar=strip;
        index=n;
        count=group->count();
        active=group->currentIndex();
        original=group->currentWidget();
        target=group->widget(n);
        tip=strip->tabToolTip(n);
        pageTitle=target->windowTitle();
        return true;
    }

    bool valid() const
    {
        QtPage now;
        return age.isValid() && age.elapsed()<=30000 && target && original &&
            now.describe(top,tabs,index) && now.bar==bar && now.label==label && now.title==title &&
            now.active==active && now.count==count && now.original==original &&
            now.target==target && now.area==area && now.tip==tip && now.pageTitle==pageTitle &&
            document.same(now.document);
    }

    bool choose() const
    {
        if (active!=index) tabs->setCurrentIndex(index);
        // A slot may veto, replace a page or even destroy the window.
        QtPage now;
        return target && now.describe(top,tabs,index) && now.bar==bar && now.target==target &&
            now.original==target && now.active==index && now.label==label;
    }
};

class QtPages {
    QHash<QByteArray,QtPage> pinned;
public:
    QByteArray list(QWidget *top)
    {
        pinned.clear();
        QJsonArray items;
        const auto groups=top->findChildren<QTabWidget *>();
        if (groups.size()>128) return "[]";
        int total=0;
        for (auto *group:groups) {
            if (group->window()!=top || !group->isVisibleTo(top)) continue;
            if (group->count()>256-total) { pinned.clear(); return "[]"; }
            total+=group->count();
            for (int i=0;i<group->count();++i) {
                QtPage row;
                if (!row.describe(top,group,i)) continue;
                if (items.size()>=64) { pinned.clear(); return "[]"; }
                row.age.start();
                row.key=QUuid::createUuid().toRfc4122().toHex();
                pinned.insert(row.key,row);
                QJsonObject data;
                data.insert(QStringLiteral("ticket"),QString::fromLatin1(row.key));
                data.insert(QStringLiteral("label"),row.label);
                data.insert(QStringLiteral("selected"),row.active==row.index);
                data.insert(QStringLiteral("x"),row.area.x());
                data.insert(QStringLiteral("y"),row.area.y());
                data.insert(QStringLiteral("w"),row.area.width());
                data.insert(QStringLiteral("h"),row.area.height());
                items.append(data);
            }
        }
        QJsonObject result;
        result.insert(QStringLiteral("items"),items);
        return QJsonDocument(result).toJson(QJsonDocument::Compact);
    }

    bool take(const QByteArray &key,QtPage &selected)
    {
        selected=pinned.value(key);
        pinned.clear();
        return selected.key==key && selected.valid();
    }
};
}
