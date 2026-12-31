// Logical hit testing for a single action frame. No focus or input APIs.
// No raw addresses, text contents or accessibility properties cross the pipe.
#pragma once
#include <QAbstractSpinBox>
#include <QComboBox>
#include <QLineEdit>
#include <QTextEdit>
#include <QPlainTextEdit>
#include "scene.h"

namespace {
bool ownsInteraction(QWidget *top)
{
    auto *popup=QApplication::activePopupWidget();
    if (popup) return popup==top;
    auto *modal=QApplication::activeModalWidget();
    return !modal || modal==top;
}

class WidgetRoute {
    struct Layer {
        QPointer<QWidget> node;
        QRect geometry;
        QRegion mask;
        bool transparent,enabled;
        bool operator==(const Layer &o) const
        {
            return node && node==o.node && geometry==o.geometry && mask==o.mask &&
                transparent==o.transparent && enabled==o.enabled;
        }
    };
    static QList<Layer> layers(QWidget *node)
    {
        QList<Layer> list;
        // QWidget::raise, lower and stackUnder change the order of widget
        // siblings. Identical pixels cannot distinguish those recipients.
        for (QObject *obj : node->children()) {
            auto *child=qobject_cast<QWidget *>(obj);
            if (!child || child->isWindow() || !child->isVisibleTo(node)) continue;
            Layer layer;
            layer.node=child;
            layer.geometry=child->geometry();
            layer.mask=child->mask();
            layer.transparent=child->testAttribute(Qt::WA_TransparentForMouseEvents);
            layer.enabled=child->isEnabled();
            list.append(layer);
        }
        return list;
    }
    struct Entry {
        QList<Layer> children;
        QPointer<QWidget> node,parent;
        QSharedPointer<SceneBinding> scene;
        QRect geometry;
        bool view=false;
    };
    QHash<QWidget *,Entry> entries;
    QPointer<QWidget> root,recipient;
    QByteArray ticket;
    QElapsedTimer age;
    qreal scale=0;
    bool bound=false;

    static bool sensitive(QWidget *node)
    {
        auto *combo=qobject_cast<QComboBox *>(node);
        return qobject_cast<QLineEdit *>(node) || qobject_cast<QTextEdit *>(node) ||
            qobject_cast<QPlainTextEdit *>(node) || qobject_cast<QAbstractSpinBox *>(node) ||
            (combo && combo->isEditable()) ||
            (node->inputMethodHints() & (Qt::ImhHiddenText|Qt::ImhSensitiveData));
    }

    static bool sameLayers(const QList<Layer> &a,const QList<Layer> &b)
    {
        if (a.size()!=b.size()) return false;
        for (int i=0;i<a.size();++i) if (!(a.at(i)==b.at(i))) return false;
        return true;
    }

    bool chain(QWidget *node,const QList<QPoint> &route,const QList<QPoint> &motion,bool next) const
    {
        int depth=0;
        for (;node;node=node->parentWidget()) {
            if (++depth>96 || !node->isEnabled() || !node->isVisibleTo(root) ||
                sensitive(node) || !node->mask().isEmpty()) return false;
            auto it=entries.constFind(node);
            if (it==entries.cend() || it->node!=node || it->geometry!=node->geometry() ||
                it->parent!=node->parentWidget() || !sameLayers(it->children,layers(node))) return false;
            if (it->view) {
                auto *view=qobject_cast<QGraphicsView *>(node);
                if (!view || !it->scene || !view->viewport()) return false;
                QList<QPoint> points;
                for (const auto &p:route) points.append(view->viewport()->mapFrom(root,p));
                QList<QPoint> steps;
                for (const auto &p:motion) steps.append(view->viewport()->mapFrom(root,p));
                if (!it->scene->verify(view,points,steps,next)) return false;
            }
            if (node==root) return true;
        }
        return false;
    }

public:
    QByteArray pin(QWidget *top)
    {
        entries.clear();
        ticket.clear();
        age.invalidate();
        root=top;
        bound=false;
        recipient=nullptr;
        scale=top->devicePixelRatioF();
        if (!std::isfinite(scale) || scale<=0) return {};
        auto children=top->findChildren<QWidget *>();
        if (children.size()>8192) return {};
        children.append(top);
        for (auto *w : children) {
            if (w->window()!=top || !w->isVisibleTo(top) || !w->isEnabled()) continue;
            Entry row;
            row.node=w;
            row.parent=w->parentWidget();
            row.geometry=w->geometry();
            row.children=layers(w);
            if (auto *view=qobject_cast<QGraphicsView *>(w)) {
                row.view=true;
                row.scene.reset(new SceneBinding());
                if (!row.scene->pin(view)) row.scene.clear();
            }
            entries.insert(w,row);
        }
        ticket=QUuid::createUuid().toRfc4122().toHex();
        age.start();
        return ticket;
    }

    QByteArray check(QWidget *top,const int *points,bool next=false)
    {
        if (!age.isValid() || age.elapsed()>60000 || root!=top || !ownsInteraction(top) ||
            !top->isEnabled() || top->devicePixelRatioF()!=scale || (bound && !recipient)) return {};
        if (next && !bound) return {};
        QWidget *hit=nullptr;
        QList<QPoint> path,motion;
        for (int i=0;i<=8;i++) {
            const qreal x=(points[0]+(points[2]-points[0])*i/8)/scale;
            const qreal y=(points[1]+(points[3]-points[1])*i/8)/scale;
            motion.append(QPoint(qRound(x),qRound(y)));
            for (int xx : {int(std::floor(x)),qRound(x)})
                for (int yy : {int(std::floor(y)),qRound(y)}) {
                    if (!top->rect().contains(xx,yy)) return {};
                    if (!path.contains(QPoint(xx,yy))) path.append(QPoint(xx,yy));
                    auto *current=top->childAt(xx,yy);
                    if (!current) current=top;
                    if (!hit) hit=current;
                    if (hit!=current) return {};
                }
        }
        if (!hit || (bound && hit!=recipient) || !chain(hit,path,motion,next)) return {};
        bound=true;
        recipient=hit;
        return ticket;
    }
};
}
