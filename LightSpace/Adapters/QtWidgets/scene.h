// A description belongs to one view in one local frame. Item pointers are
// compared only to live objects returned by Qt; never dereference a stored
// address or send addresses or scene contents to a client.
#pragma once
#include <QGraphicsItem>
#include <QGraphicsObject>
#include <QGraphicsProxyWidget>
#include <QGraphicsTextItem>
#include <QSharedPointer>

namespace {
class SceneBinding {
    struct Item {
        quintptr id,parent;
        QPointer<QGraphicsObject> object;
        bool managed,enabled;
        int type;
        Qt::MouseButtons buttons;
        QGraphicsItem::GraphicsItemFlags flags;
        QRectF bounds;
        QTransform transform;
        qreal z,opacity;

        explicit Item(QGraphicsItem *p) : id(quintptr(p)),parent(quintptr(p->parentItem())),
            object(p->toGraphicsObject()),managed(!object.isNull()),enabled(p->isEnabled()),
            type(p->type()),buttons(p->acceptedMouseButtons()),flags(p->flags()),bounds(p->boundingRect()),
            transform(p->sceneTransform()),z(p->zValue()),opacity(p->effectiveOpacity()) {}
        bool matches(const Item &x,bool moving=false) const
        {
            if (id!=x.id || parent!=x.parent || managed!=x.managed || (managed && (!object || object!=x.object)) ||
                type!=x.type || enabled!=x.enabled || flags!=x.flags || buttons!=x.buttons) return false;
            return moving || (bounds==x.bounds && transform==x.transform && z==x.z && opacity==x.opacity);
        }
    };
    QPointer<QGraphicsScene> scene;
    QPointer<QWidget> port;
    QTransform transform;
    QList<Item> original;
    QList<quintptr> pressed;
    quintptr grab=0,selected=0;
    int steps=0;
    bool bound=false,selectionLost=false,initialSelection=false,selectionSeen=false;
    QMetaObject::Connection selection;
    // A plain QGraphicsItem has no destroyed() signal. Watch scene damage
    // only while a one-use frame is pending, without setting item data.
    QMetaObject::Connection link;
    QTimer expiry;
    QList<QRectF> changed;
    bool all=false;

    static bool inspect(QGraphicsScene *s,QList<Item> &out)
    {
        const auto nodes=s->items(Qt::DescendingOrder);
        if (nodes.size()>4096) return false;
        for (auto *p:nodes) {
            if (!p || p->scene()!=s) return false;
            if (p->isVisible()) out.append(Item(p));
        }
        return true;
    }

    static bool safe(QGraphicsItem *p)
    {
        for (int depth=0;p;p=p->parentItem()) {
            if (++depth>96 || !p->isEnabled() || p->isWidget() || p->isPanel() ||
                p->type()==QGraphicsProxyWidget::Type ||
                (p->inputMethodHints() & (Qt::ImhHiddenText|Qt::ImhSensitiveData)) ||
                (p->flags() & QGraphicsItem::ItemAcceptsInputMethod)) return false;
            if (auto *text=qgraphicsitem_cast<QGraphicsTextItem *>(p))
                if (text->textInteractionFlags() & Qt::TextEditable) return false;
        }
        return true;
    }

    // Some views implement dragging themselves and never set a scene
    // mouse grab. Only follow a single selected hit, and only along the
    // already authorized path. Selection loss invalidates even an item
    // reconstructed at the same address.
    bool watchSelection()
    {
        if (pressed.size()!=1) return true;
        initialSelection=!scene->selectedItems().isEmpty();
        selection=QObject::connect(scene,&QGraphicsScene::selectionChanged,&expiry,[this]() {
            // Selection may start on down or on the first move. Observe the
            // transition from BEFORE down: a delete and reselect at the very
            // same address is otherwise indistinguishable on the next check.
            if (!scene || initialSelection || selectionSeen) { selectionLost=true; return; }
            selectionSeen=true;
            const auto now=scene->selectedItems();
            if (now.size()!=1 || quintptr(now.first())!=pressed.first()) selectionLost=true;
        });
        return bool(selection);
    }

    bool follow(QGraphicsView *view,const QList<QPoint> &motion)
    {
        if (selectionLost) return false;
        if (grab || motion.first()==motion.last()) return selected==0;
        if (pressed.size()!=1) return true;
        const auto picked=scene->selectedItems();
        if (picked.size()!=1 || quintptr(picked.first())!=pressed.first()) return selected==0;
        if (!selected) {
            if (steps>1 || !selection || (!selectionSeen && !initialSelection)) return false;
            selected=pressed.first();
        }
        const auto hits=view->items(motion.at(steps));
        return !hits.isEmpty() && hits.first()==picked.first() && safe(picked.first());
    }

    bool moved(const Item &was,const Item &now,const QPoint &shift) const
    {
        if (!was.matches(now,true) || was.bounds!=now.bounds || was.opacity!=now.opacity ||
            !was.transform.isAffine() || !now.transform.isAffine()) return false;
        const auto &a=was.transform;
        const auto &b=now.transform;
        if (a.m11()!=b.m11() || a.m12()!=b.m12() || a.m21()!=b.m21() || a.m22()!=b.m22()) return false;
        const QPointF delta=transform.map(b.map(QPointF()))-transform.map(a.map(QPointF()));
        return qAbs(delta.x()-shift.x())<=1 && qAbs(delta.y()-shift.y())<=1;
    }

    void disarm()
    {
        QObject::disconnect(link);
        link=QMetaObject::Connection();
        QObject::disconnect(selection);
        selection=QMetaObject::Connection();
        expiry.stop();
    }

public:
    ~SceneBinding() { disarm(); }
    bool pin(QGraphicsView *v)
    {
        port=v->viewport();
        scene=v->scene();
        transform=v->viewportTransform();
        if (!scene || !port || !transform.isInvertible() || scene->thread()!=v->thread() ||
            scene->mouseGrabberItem() || !inspect(scene,original)) return false;
        link=QObject::connect(scene,&QGraphicsScene::changed,&expiry,[this](const QList<QRectF> &areas) {
            if (all) return;
            if (areas.isEmpty() || areas.size()+changed.size()>1024) { all=true; return; }
            for (const auto &area:areas) {
                if (area.isEmpty()) { all=true; return; }
                changed.append(area);
            }
        });
        expiry.setSingleShot(true);
        QObject::connect(&expiry,&QTimer::timeout,&expiry,[this](){ all=true; disarm(); });
        expiry.start(60000);
        return bool(link);
    }

    bool verify(QGraphicsView *v,const QList<QPoint> &points,const QList<QPoint> &motion,bool next)
    {
        if (!scene || !port || port!=v->viewport() || scene!=v->scene() ||
            transform!=v->viewportTransform() || points.isEmpty() || motion.size()!=9 ||
            (next && (!bound || steps>=8))) return false;
        auto *grabber=scene->mouseGrabberItem();
        if (grabber && (!next || !safe(grabber) || !pressed.contains(quintptr(grabber)))) return false;
        if (next && grab && quintptr(grabber)!=grab) return false;
        if (next) {
            QObject::disconnect(link);
            link=QMetaObject::Connection();
            grab=quintptr(grabber);
            if (!follow(v,motion)) return false;
        }
        QList<Item> current;
        if (!inspect(scene,current)) return false;
        if (!next) {
            if (original.size()!=current.size()) return false;
            for (int i=0;i<original.size();++i)
                if (!original.at(i).matches(current.at(i))) return false;
        } else {
            // A mouse grab can legitimately move an item and its children.
            // All original hits must still be live in this very same scene.
            for (auto id:pressed) {
                const Item *was=nullptr;
                for (const auto &row:original) if (row.id==id) { was=&row; break; }
                bool found=false;
                if (was) for (const auto &row:current) {
                    if (row.id!=id) continue;
                    found=id==selected ? moved(*was,row,motion.at(steps)-motion.first()) : was->matches(row,grab!=0);
                    break;
                }
                if (!found) return false;
            }
        }

        bool first=true;
        for (const auto &point:points) {
            if (!port->rect().contains(point)) return false;
            const auto stack=v->items(point);
            if (stack.size()>128) return false;
            QList<quintptr> here;
            for (auto *candidate:stack) {
                if (!safe(candidate)) return false;
                if (first) {
                    for (auto *p=candidate;p;p=p->parentItem()) {
                        auto id=quintptr(p);
                        if (!here.contains(id)) here.append(id);
                        if (here.size()>128) return false;
                    }
                }
            }
            if (!first) continue;
            first=false;
            if (!next && !here.isEmpty()) {
                bool raw=false;
                for (const auto &row:original) if (!row.managed && here.contains(row.id)) raw=true;
                if (raw) {
                    if (all) return false;
                    const auto target=v->mapToScene(point);
                    for (const auto &area:changed) if (area.contains(target)) return false;
                }
            }
            if (bound && !grab && !selected) {
                if (pressed.size()!=here.size()) return false;
                for (int i=0;i<pressed.size();++i) if (pressed.at(i)!=here.at(i)) return false;
            }
            if (!bound) {
                pressed=here;
                bound=true;
                if (motion.first()!=motion.last() && !watchSelection()) return false;
            }
        }
        if (next) ++steps;
        return !selectionLost;
    }
};
}
