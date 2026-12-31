// LightSpace Qt Widgets extension. No startup capture or input.
// One process-local Qt generic plugin, present only in an opted-in launch.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <QApplication>
#include <QGenericPlugin>
#include <QImage>
#include <QGraphicsView>
#include <QGraphicsScene>
#include <QUuid>
#include <QPointer>
#include <QTimer>
#include <QWidget>
#include <QWinEventNotifier>
#include <QtEndian>
#include <cmath>
#include "menus.h"
#include "route.h"
#include "buttons.h"
#include "pages.h"
#include "edits.h"

namespace {

constexpr int maxBytes = 8865536;

bool privateDesktop(const QString &task)
{
    HWINSTA station = GetProcessWindowStation();
    HDESK desktop = GetThreadDesktop(GetCurrentThreadId());
    USEROBJECTFLAGS flags = {};
    DWORD size = 0, receiving = 1;
    wchar_t stationName[200] = {}, desktopName[80] = {};
    return station && desktop &&
        GetUserObjectInformationW(station, UOI_FLAGS, &flags, sizeof(flags), &size) && !(flags.dwFlags & WSF_VISIBLE) &&
        GetUserObjectInformationW(desktop, UOI_IO, &receiving, sizeof(receiving), &size) && !receiving &&
        GetUserObjectInformationW(station, UOI_NAME, stationName, sizeof(stationName), &size) &&
        QString::fromWCharArray(stationName).startsWith("Service-0x",Qt::CaseInsensitive) &&
        GetUserObjectInformationW(desktop, UOI_NAME, desktopName, sizeof(desktopName), &size) &&
        QString::fromWCharArray(desktopName) == "LightSpace_" + task;
}

bool windowMatches(QWidget *widget, HWND hwnd, RECT &size)
{
    DWORD owner = 0;
    return widget && widget->isWindow() && widget->isVisible() && !widget->isMinimized() &&
        reinterpret_cast<HWND>(widget->internalWinId()) == hwnd && GetAncestor(hwnd,GA_ROOT)==hwnd &&
        GetWindowThreadProcessId(hwnd,&owner)==GetCurrentThreadId() && owner==GetCurrentProcessId() &&
        !IsIconic(hwnd) && GetClientRect(hwnd,&size) &&
        size.right>=20 && size.bottom>=20 && size.right<=4096 && size.bottom<=4096 &&
        size.right*size.bottom<=4400000;
}

// Only one visible QGraphicsView in the requested top-level QWidget.
// Bind the ticket to the same view, viewport and scene, not its screen position.
struct Canvas {
    WidgetRoute targets;
    QPointer<QGraphicsView> view;
    QPointer<QWidget> viewport;
    QPointer<QGraphicsScene> scene;
    QRect area;
    QByteArray identity;

    bool read(QWidget *top, qreal scale, const int *points,bool next=false)
    {
        QGraphicsView *target=nullptr;
        const auto list=top->findChildren<QGraphicsView *>();
        for (auto *candidate : list) {
            if (!candidate->isVisibleTo(top) || candidate->window()!=top) continue;
            if (target) return false;
            target=candidate;
        }
        if (!target || !target->scene() || !target->isEnabled()) return false;
        QWidget *field=target->viewport();
        if (!field || !field->isVisibleTo(top) || !field->isEnabled() ||
            field->window()!=top || field->devicePixelRatioF()!=scale ||
            !field->mask().isEmpty()) return false;
        QRect visible(field->mapTo(top,QPoint(0,0)),field->size());
        if (!top->rect().contains(visible) || visible.width()<20 || visible.height()<20) return false;
        for (auto *node=field;node!=top;node=node->parentWidget()) {
            if (!node || node->isWindow() || !node->isVisibleTo(top) || !node->mask().isEmpty() ||
                !QRect(node->mapTo(top,QPoint(0,0)),node->size()).contains(visible)) return false;
        }
        // The selected scene must not lie behind a sibling overlay. Qt returns
        // a widget in this window only. No desktop/global hit test is used.
        for (const auto &p : {visible.center(),visible.topLeft(),visible.topRight(),visible.bottomLeft(),visible.bottomRight()}) {
            auto *hit=top->childAt(p);
            if (hit!=field) return false;
        }
        auto x=qRound(visible.x()*scale), y=qRound(visible.y()*scale);
        area=QRect(x,y,qRound((visible.x()+visible.width())*scale)-x,
                       qRound((visible.y()+visible.height())*scale)-y);
        // On action revalidation check the exact eight movement steps and
        // the press point against Qt's logical child stack. Independent of
        // native HWND hit checks (a QWidget may have no HWND of its own).
        if (points) {
            for (int i=0;i<=8;i++) {
                const int px=points[0]+(points[2]-points[0])*i/8;
                const int py=points[1]+(points[3]-points[1])*i/8;
                if (px<0 || py<0 || px>=area.width() || py>=area.height()) return false;
                const qreal lx=(area.x()+px)/scale, ly=(area.y()+py)/scale;
                for (int x : {int(std::floor(lx)),qRound(lx)})
                    for (int y : {int(std::floor(ly)),qRound(ly)})
                        if (top->childAt(x,y)!=field) return false;
            }
        }
        if (points) {
            int full[]={area.x()+points[0],area.y()+points[1],area.x()+points[2],area.y()+points[3]};
            if (targets.check(top,full,next).isEmpty()) return false;
        }
        if (target!=view || field!=viewport || target->scene()!=scene) {
            view=target;
            viewport=field;
            scene=target->scene();
            identity=QUuid::createUuid().toRfc4122().toHex();
        }
        return true;
    }

    QByteArray metadata() const
    {
        return "LSC1|"+identity+"|"+QByteArray::number(area.x())+"|"+QByteArray::number(area.y())+
                "|"+QByteArray::number(area.width())+"|"+QByteArray::number(area.height())+"|";
    }
};

QByteArray currentImage(HWND hwnd, const QString &task, Canvas *canvas, const int *points)
{
    if (!hwnd || !privateDesktop(task)) return {};
    QPointer<QWidget> widget = QWidget::find(reinterpret_cast<WId>(hwnd));
    RECT before={}, after={};
    if (!windowMatches(widget,hwnd,before)) return {};
    // QWidget::render cannot promise the contents of separately composited
    // child surfaces. Refuse known cases instead of returning their chrome.
    if (widget->inherits("QOpenGLWidget") || widget->inherits("QWindowContainer") ||
        widget->inherits("QQuickWidget") || widget->inherits("QWebEngineView")) return {};
    const auto children=widget->findChildren<QWidget *>();
    for (const auto *child : children) {
        if (!child->isWindow() && child->isVisibleTo(widget) &&
            (child->inherits("QOpenGLWidget") || child->inherits("QWindowContainer") ||
             child->inherits("QQuickWidget") || child->inherits("QWebEngineView"))) return {};
    }
    qreal ratio=widget->devicePixelRatioF();
    if (!std::isfinite(ratio) || ratio<=0 ||
        std::abs(ratio*widget->width()-before.right)>1 || std::abs(ratio*widget->height()-before.bottom)>1) return {};
    QByteArray region;
    if (canvas) {
        if (!widget->mask().isEmpty() || (!points && canvas->targets.pin(widget).isEmpty()) ||
            !canvas->read(widget,ratio,points)) return {};
        region=canvas->metadata();
    }
    QSize pixels(before.right,before.bottom);
    if (canvas) {
        if (!QRect(QPoint(),pixels).contains(canvas->area)) return {};
        pixels=canvas->area.size();
    }
    QImage image(pixels,QImage::Format_RGB32);
    if (image.isNull() || image.bytesPerLine()!=pixels.width()*4) return {};
    image.setDevicePixelRatio(ratio);
    image.fill(0xffff00fb);
    // Render only the actual viewport, with no child widgets. In
    // particular, a sibling floating panel outside the gesture route must
    // never contribute pixels to a scene-only response.
    if (canvas) canvas->viewport->render(&image,QPoint(),QRegion(),QWidget::DrawWindowBackground);
    else widget->render(&image);
    if (!privateDesktop(task) || !windowMatches(widget,hwnd,after) || !EqualRect(&before,&after) ||
        widget->devicePixelRatioF()!=ratio) return {};
    if (canvas) {
        if (!canvas->read(widget,ratio,points) || region!=canvas->metadata() ||
            !widget->mask().isEmpty() || canvas->area.size()!=pixels) return {};
    }
    // The agent's established client frame protocol expects raw DEFLATE.
    // qCompress wraps it in a BE byte count and a zlib header/checksum.
    const int length=image.width()*image.height()*4;
    auto wrapped=qCompress(image.constBits(),length,1);
    if (wrapped.size()<=10 || wrapped.size()-10>maxBytes ||
        qFromBigEndian<quint32>(wrapped.constData())!=quint32(length) ||
        (quint8(wrapped.at(4))&15)!=8 || (quint8(wrapped.at(5))&32)!=0 ||
        qFromBigEndian<quint16>(wrapped.constData()+4)%31!=0) return {};
    auto body=region+wrapped.mid(6,wrapped.size()-10).toBase64();
    QByteArray message(4,0);
    qToLittleEndian<quint32>(body.size(),reinterpret_cast<uchar*>(message.data()));
    message.append(body);
    return message;
}

QByteArray packet(const QByteArray &body)
{
    if (body.isEmpty() || body.size()>262144) return {};
    QByteArray result(4,0);
    qToLittleEndian<quint32>(body.size(),reinterpret_cast<uchar*>(result.data()));
    result.append(body);
    return result;
}

// Use the application event dispatcher for local pipe completions. Idle tasks
// wait on one kernel event, with no timer, window enumeration or polling.
class Endpoint final : public QObject
{
    enum Phase { Connect, Length, Window, Challenge, GrantLength, Grant, Invoking, Reply, Closing };
    Phase phase = Connect;
    Canvas canvas;
    WidgetRoute hits;
    QtMenuBook book;
    QtEntry waiting;
    QtToolBook tools;
    QtPages pages;
    QtPage selecting;
    QtButton tool,pressing;
    QtEditBook edits;
    QtEditRequest editing;
    HANDLE broker = nullptr;
    DWORD brokerPid = 0;
    QString task;
    HANDLE pipe = INVALID_HANDLE_VALUE;
    OVERLAPPED pending = {};
    QWinEventNotifier *watch = nullptr;
    QTimer timeout;
    QByteArray buffer;
    int offset = 0;
    bool active = false;
    quint64 invocation=0;

    bool peer() const
    {
        ULONG client=0;
        return WaitForSingleObject(broker,0)==WAIT_TIMEOUT &&
            GetNamedPipeClientProcessId(pipe,&client) && client==brokerPid && privateDesktop(task);
    }

    void stopTransfer()
    {
        if (active) {
            CancelIoEx(pipe,&pending);
            DWORD bytes;
            GetOverlappedResult(pipe,&pending,&bytes,TRUE);
            active=false;
        }
    }

    void again()
    {
        timeout.stop();
        stopTransfer();
        DisconnectNamedPipe(pipe);
        buffer.clear();
        waiting=QtEntry();
        selecting=QtPage();
        pressing=QtButton();
        editing=QtEditRequest();
        offset=0;
        phase=Connect;
        ResetEvent(pending.hEvent);
        // Avoid C++ standard-library types in Qt DLL imports. Deployed Qt
        // builds can use a different C++ library than the extension SDK.
        QMetaObject::invokeMethod(this,[this](){ issue(); },Qt::QueuedConnection);
    }

    void issue()
    {
        const auto event=pending.hEvent;
        ResetEvent(event);
        pending={};
        pending.hEvent=event;
        DWORD immediate=0;
        BOOL done;
        if (phase==Connect) done=ConnectNamedPipe(pipe,&pending);
        else if (phase==Reply || phase==Challenge) done=WriteFile(pipe,buffer.constData()+offset,DWORD(buffer.size()-offset),&immediate,&pending);
        else done=ReadFile(pipe,buffer.data()+offset,DWORD(buffer.size()-offset),&immediate,&pending);
        auto err=done?ERROR_SUCCESS:GetLastError();
        if (!done && err!=ERROR_IO_PENDING) {
            if (phase==Connect) {
                if (err==ERROR_PIPE_CONNECTED) connected();
                else watch->setEnabled(false);
            } else again();
            return;
        }
        active=true;
        if (done) SetEvent(event);
    }

    void connected()
    {
        if (!peer()) { again(); return; }
        timeout.start(3300);
        phase=Length;
        offset=0;
        buffer.resize(4);
        issue();
    }

    void respond(const QByteArray &status,Phase next=Reply)
    {
        if (!peer()) { again(); return; }
        buffer=packet(status);
        offset=0;
        phase=next;
        timeout.start(2400);
        issue();
    }

    bool tick(const QList<QByteArray> &parts,quint32 &issued)
    {
        if (parts.size()!=((!parts.isEmpty() && parts[0]=="edit") ? 5 : 3) || parts[1].size()!=32) return false;
        bool ok=false;
        issued=parts[2].toUInt(&ok,10);
        return ok && QByteArray::number(issued)==parts[2] && quint32(GetTickCount()-issued)<=200;
    }

    void command()
    {
        const auto parts=buffer.split(':');
        quint32 issued=0;
        if (!tick(parts,issued)) { respond("stale"); return; }
        if (parts[0]=="edit") {
            if (!editing.prepare(parts,edits)) { respond("stale"); return; }
        } else if (parts[0]=="tab") {
            if (!pages.take(parts[1],selecting)) { respond("stale"); return; }
        } else if (parts[0]=="tap") {
            pressing=tool;
            tool=QtButton();
            if (parts[1]!=pressing.key || !pressing.valid()) { respond("stale"); return; }
        } else if (!book.take(parts[1],waiting) || !QtMenuBook::valid(waiting)) { respond("stale"); return; }
        // The application has resolved the action. Ask the original broker
        // to recheck its live grant now, before any application state changes.
        respond("ready:"+parts[1],Challenge);
    }

    void dispatch()
    {
        QtEntry item=waiting;
        waiting=QtEntry();
        QtButton saved=pressing;
        pressing=QtButton();
        const bool tap=!saved.key.isEmpty();
        auto parts=buffer.split(':');
        quint32 issued=0;
        if (!selecting.key.isEmpty()) {
            QtPage page=selecting;
            selecting=QtPage();
            RECT bounds={};
            if (!tick(parts,issued) || parts[0]!="go" || parts[1]!=page.key || !page.valid() ||
                !peer() || !windowMatches(page.top,reinterpret_cast<HWND>(page.top->internalWinId()),bounds) ||
                quint32(GetTickCount()-issued)>200) { respond("stale"); return; }
            phase=Invoking;
            respond(page.choose() ? "verified" : "unknown");
            return;
        }
        if (!editing.row.key.isEmpty()) {
            QtEditRequest edit=editing;
            editing=QtEditRequest();
            QString before;
            RECT bounds={};
            if (!tick(parts,issued) || parts[0]!="go" || parts[1]!=edit.row.key ||
                !edit.row.valid(before) || !peer() ||
                !windowMatches(edit.row.top,reinterpret_cast<HWND>(edit.row.top->internalWinId()),bounds) ||
                quint32(GetTickCount()-issued)>200) { respond("stale"); return; }
            phase=Invoking;
            respond(edit.apply(before) ? "verified" : "unknown");
            return;
        }
        if (!tick(parts,issued) || parts[0]!="go" || parts[1]!=(tap ? saved.key : item.key) ||
            !(tap ? saved.valid() : QtMenuBook::valid(item))) { respond("stale"); return; }
        auto top=tap ? saved.top : item.top;
        auto target=reinterpret_cast<HWND>(top->internalWinId());
        RECT bounds={};
        // Queue only the acknowledgement. A modal action may enter a nested
        // event loop. The call to trigger() itself never waits in a queue.
        phase=Invoking;
        const auto serial=++invocation;
        if (!QMetaObject::invokeMethod(this,[this,serial]() {
            if (phase!=Invoking || serial!=invocation) return;
            // Qt 5 unregisters its wait before emitting activated(). A
            // synchronous modal action can keep that callback on the stack
            // for the entire dialog. Re-arm from the nested event loop so
            // the new, separately authorized dialog request can be served.
            watch->setEnabled(false);
            watch->setEnabled(true);
            respond("queued");
        },Qt::QueuedConnection) || !peer() || !windowMatches(top,target,bounds) ||
            quint32(GetTickCount()-issued)>200) { respond("stale"); return; }
        if (tap) saved.button->click();
        else item.path.last()->trigger();
    }

    void advance()
    {
        if (!active) return;
        DWORD done=0;
        if (!GetOverlappedResult(pipe,&pending,&done,FALSE)) {
            if (GetLastError()==ERROR_IO_INCOMPLETE) return;
            active=false;
            again();
            return;
        }
        active=false;
        ResetEvent(pending.hEvent);
        if (phase==Connect) { connected(); return; }
        if (phase==Closing || !done || !peer() || done>DWORD(buffer.size()-offset)) { again(); return; }
        offset+=int(done);
        if (offset<buffer.size()) { issue(); return; }
        offset=0;
        if (phase==Challenge) {
            phase=GrantLength;
            buffer.resize(4);
        } else if (phase==Grant) {
            timeout.stop();
            dispatch();
            return;
        } else if (phase==Length || phase==GrantLength) {
            quint32 n=qFromLittleEndian<quint32>(buffer.constData());
            if (!n || n>(phase==Length ? 8120U : 47U)) { again(); return; }
            phase=phase==Length ? Window : Grant;
            buffer.resize(int(n));
        } else if (phase==Window) {
            bool ok=false;
            if (buffer=="hello") {
                respond("LSW1:"+QByteArray::number(QT_VERSION_MAJOR));
                return;
            }
            const bool edit=buffer.startsWith("edit:");
            if (buffer.size()>47 && !edit) { again(); return; }
            if (edit || buffer.startsWith("tab:") || buffer.startsWith("run:") || buffer.startsWith("tap:")) {
                timeout.stop();
                command();
                return;
            }
            const bool keys=buffer.startsWith("keys:");
            const bool button=buffer.startsWith("tool:");
            const bool listButtons=buffer.startsWith("tools:");
            const bool listPages=buffer.startsWith("pages:");
            const bool menus=buffer.startsWith("menus:");
            const bool crop=buffer.startsWith("canvas:");
            const bool modal=buffer.startsWith("modal:");
            const bool pin=buffer.startsWith("pin:");
            const bool hit=buffer.startsWith("hit:") || buffer.startsWith("follow:");
            const bool track=buffer.startsWith("track:") || buffer.startsWith("trace:");
            const bool next=buffer.startsWith("follow:") || buffer.startsWith("trace:");
            if (keys || listButtons || listPages || button || menus || crop || pin || hit || track || modal) buffer.remove(0,buffer.indexOf(':')+1);
            const auto fields=buffer.split(':');
            if (fields.size()!=(button ? 3 : (hit || track || (crop && fields.size()>1)) ? 5 : 1)) { again(); return; }
            qlonglong value=fields[0].toLongLong(&ok,10);
            if (!ok || !value || QByteArray::number(value)!=fields[0]) { again(); return; }
            int route[4]={};
            for (int i=1;i<fields.size();i++) {
                int coordinate=fields[i].toInt(&ok,10);
                if (!ok || coordinate<0 || coordinate>=4096 ||
                    QByteArray::number(coordinate)!=fields[i]) { again(); return; }
                route[i-1]=coordinate;
            }
            timeout.stop();
            auto h=reinterpret_cast<HWND>(qintptr(value));
            if (keys || listButtons || listPages || button || menus || pin || hit || track || modal) {
                RECT rect={};
                auto *widget=QWidget::find(reinterpret_cast<WId>(h));
                if (!windowMatches(widget,h,rect)) { again(); return; }
                if (keys) buffer=packet(edits.enumerate(widget));
                else if (listButtons) buffer=packet(tools.pin(widget));
                else if (listPages) buffer=packet(pages.list(widget));
                else if (button) buffer=packet(tools.issue(widget,QPoint(route[0],route[1]),tool));
                else if (menus) buffer=packet(book.enumerate(widget));
                else if (modal) buffer=packet(ownsInteraction(widget) && widget->isEnabled() &&
                    (QApplication::activePopupWidget()==widget || QApplication::activeModalWidget()==widget)
                    ? "active" : "no");
                else if (pin) buffer=packet(hits.pin(widget));
                else if (hit) buffer=packet(hits.check(widget,route,next));
                else {
                    const qreal scale=widget->devicePixelRatioF();
                    if (!std::isfinite(scale) || scale<=0 || !ownsInteraction(widget) ||
                        !widget->isEnabled() || !widget->mask().isEmpty() ||
                        !canvas.read(widget,scale,route,next)) { again(); return; }
                    buffer=packet(canvas.metadata());
                }
            } else {
                buffer=currentImage(h,task,crop ? &canvas : nullptr,fields.size()==5 ? route : nullptr);
            }
            if (buffer.isEmpty() || !peer()) { again(); return; }
            phase=Reply;
            timeout.start(3000);
        } else {
            // Wait for the agent to consume the frame and close. Do not
            // flush a pipe synchronously on the application's UI thread.
            phase=Closing;
            buffer=QByteArray(1,0);
        }
        issue();
    }

public:
    bool start(const QString &name, DWORD pid)
    {
        task=name;
        brokerPid=pid;
        if (!privateDesktop(task)) return false;
        BOOL inJob=FALSE;
        wchar_t user[128]={};
        DWORD size=128;
        if (!IsProcessInJob(GetCurrentProcess(),nullptr,&inJob) || !inJob ||
            !GetUserNameW(user,&size) || _wcsicmp(user,L"LightSpaceAgent")) return false;
        broker=OpenProcess(SYNCHRONIZE|PROCESS_QUERY_LIMITED_INFORMATION,FALSE,pid);
        wchar_t path[1024]={};
        size=1024;
        if (!broker || !QueryFullProcessImageNameW(broker,0,path,&size) ||
            !QString::fromWCharArray(path).endsWith("\\LightSpace.Agent.exe",Qt::CaseInsensitive)) return false;
        auto pipeName=QStringLiteral("\\\\.\\pipe\\LightSpace.Form.")+task+"."+QString::number(GetCurrentProcessId());
        pipe=CreateNamedPipeW(reinterpret_cast<LPCWSTR>(pipeName.utf16()),
            PIPE_ACCESS_DUPLEX|FILE_FLAG_FIRST_PIPE_INSTANCE|FILE_FLAG_OVERLAPPED,
            PIPE_TYPE_BYTE|PIPE_READMODE_BYTE|PIPE_REJECT_REMOTE_CLIENTS,1,65536,256,0,nullptr);
        if (pipe==INVALID_HANDLE_VALUE) return false;
        pending.hEvent=CreateEventW(nullptr,TRUE,FALSE,nullptr);
        if (!pending.hEvent) return false;
        watch=new QWinEventNotifier(pending.hEvent,this);
        timeout.setSingleShot(true);
        connect(watch,&QWinEventNotifier::activated,this,[this](){ advance(); });
        connect(&timeout,&QTimer::timeout,this,[this](){ again(); });
        issue();
        return true;
    }

    ~Endpoint() override
    {
        delete watch;
        stopTransfer();
        if (pipe!=INVALID_HANDLE_VALUE) CloseHandle(pipe);
        if (pending.hEvent) CloseHandle(pending.hEvent);
        if (broker) CloseHandle(broker);
    }
};

} // namespace

class LightSpaceWidgets final : public QGenericPlugin
{
    Q_OBJECT
    Q_PLUGIN_METADATA(IID QGenericPluginFactoryInterface_iid FILE "widgets.json")
public:
    QObject *create(const QString &key,const QString &spec) override
    {
        if (key.toLower()!="lightspacewidgets") return nullptr;
        const auto parts=spec.split(':');
        if (parts.size()!=2 || parts[1].size()!=32) return nullptr;
        for (QChar c : parts[1]) if (!QStringLiteral("0123456789abcdef").contains(c)) return nullptr;
        bool ok=false;
        DWORD pid=parts[0].toUInt(&ok);
        if (!ok || !pid) return nullptr;
        auto listener=new Endpoint;
        if (!listener->start(parts[1],pid)) { delete listener; return nullptr; }
        // This specification is bound to this launch only, never the
        // application's subsequent children. No key or pointer synthesis.
        qunsetenv("QT_QPA_GENERIC_PLUGINS");
        qunsetenv("QT_PLUGIN_PATH");
        // Native shell dialogs may require a loaded interactive profile.
        // Keep new dialogs on this opted-in task's own QWidget surfaces.
        QCoreApplication::setAttribute(Qt::AA_DontUseNativeDialogs,true);
        return listener;
    }
};

#include "widgets.moc"
