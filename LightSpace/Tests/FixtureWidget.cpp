// Synthetic guard tests only. Never runs outside the dedicated task station.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <QApplication>
#include <QMainWindow>
#include <QDialog>
#include <QPushButton>
#include <QTabWidget>
#include <QToolButton>
#include <QMenuBar>
#include <QMenu>
#include <QLineEdit>
#include <QComboBox>
#include <QLabel>
#include <QFile>
#include <QGraphicsView>
#include <QGraphicsScene>
#include <QGraphicsSceneMouseEvent>
#include <QGraphicsProxyWidget>
#include <QGraphicsRectItem>
#include <QStackedWidget>
#include <QPainter>
#include <QMouseEvent>
#include <QTimer>
#include <new>

namespace {
QString root;
void writeMark(const QString &name)
{
    QFile out(root+name);
    if (!out.open(QIODevice::Append) || out.write("x")!=1) qFatal("Cannot record QA event");
}

void sampleEvent(QMouseEvent *e)
{
    QFile out(root+"timeline");
    if (!out.open(QIODevice::Append)) qFatal("Missing timeline");
    out.write(QByteArray::number(uint(GetTickCount()))+" / "+QByteArray::number(qulonglong(e->timestamp()))+
        " interval="+QByteArray::number(QApplication::doubleClickInterval())+
        " type="+QByteArray::number(int(e->type()))+"\n");
}

class Layer : public QWidget
{
    const QString mark;
public:
    Layer(QWidget *page,const QString &label) : QWidget(page),mark(label) { setGeometry(395,356,80,32); }
    void paintEvent(QPaintEvent *) override { QPainter(this).fillRect(rect(),QColor(44,116,188)); }
    void mousePressEvent(QMouseEvent *e) override { writeMark(mark); e->accept(); }
};

class Receiver : public QGraphicsRectItem
{
    const QString mark;
public:
    Receiver(const QString &label) : QGraphicsRectItem(80,42,70,64),mark(label)
    {
        setPen(Qt::NoPen);
        setBrush(QColor(43,118,207));
    }
    void mousePressEvent(QGraphicsSceneMouseEvent *e) override { writeMark(mark); e->accept(); }
    void mouseMoveEvent(QGraphicsSceneMouseEvent *e) override { writeMark(mark+"-move"); e->accept(); }
    void mouseReleaseEvent(QGraphicsSceneMouseEvent *e) override { writeMark(mark+"-up"); e->accept(); }
};

class View : public QGraphicsView
{
public:
    bool replace=false, routeItems=false, swapOnDown=false, watchPaint=false;
    void paintEvent(QPaintEvent *event) override
    {
        if (watchPaint) writeMark("view-paint");
        QGraphicsView::paintEvent(event);
    }
    Receiver *front=nullptr,*spare=nullptr;
    QByteArray manual;
    QPoint start;
    void objects(const QByteArray &style=QByteArray())
    {
        manual=style;
        routeItems=true;
        swapOnDown=false;
        resetTransform();
        scene()->clear();
        front=new Receiver("front");
        spare=new Receiver("spare");
        spare->hide();
        if (!manual.isEmpty()) front->setFlag(QGraphicsItem::ItemIsSelectable);
        scene()->addItem(front);
        scene()->addItem(spare);
        scene()->addRect(275,45,43,68,QPen(Qt::NoPen),QBrush(QColor(24,145,59)));
    }
    void swap()
    {
        front->hide(); spare->show();
    }
    void proxy()
    {
        auto *masked=new QLineEdit("QA-FIELD");
        masked->setEchoMode(QLineEdit::Password);
        masked->setFixedSize(70,64);
        auto *item=scene()->addWidget(masked);
        item->setPos(80,42);
    }
    explicit View(QWidget *page) : QGraphicsView(page) { resetScene(); }
    void resetScene()
    {
        auto *fresh=new QGraphicsScene(0,0,400,220,this);
        fresh->setBackgroundBrush(QColor(233,237,240));
        fresh->addRect(90,52,80,44,QPen(Qt::NoPen),QBrush(QColor(20,125,112)));
        fresh->addRect(270,87,50,66,QPen(Qt::NoPen),QBrush(QColor(177,95,30)));
        auto *old=scene();
        setScene(fresh);
        if (old) old->deleteLater();
    }
    void reuseItem()
    {
        // Deterministically reuse the address and geometry of a plain item.
        scene()->removeItem(front);
        front->~Receiver();
        front=new(front) Receiver("reused");
        front->setFlag(QGraphicsItem::ItemIsSelectable);
        scene()->addItem(front);
        front->setSelected(true);
    }
    void mousePressEvent(QMouseEvent *e) override
    {
        if (routeItems) {
            writeMark("view-down");
            if (!manual.isEmpty()) {
                start=e->pos();
                front->setSelected(true);
                if (manual=="manualDownReuse") reuseItem();
                e->accept();
                return;
            }
            QGraphicsView::mousePressEvent(e);
            if (swapOnDown) { swapOnDown=false; swap(); }
            return;
        }
        e->accept();
        sampleEvent(e); writeMark("press");
        if (replace) { replace=false; resetScene(); }
    }
    void mouseDoubleClickEvent(QMouseEvent *e) override { e->accept(); sampleEvent(e); writeMark("double"); }
    void mouseReleaseEvent(QMouseEvent *e) override
    {
        if (routeItems) {
            writeMark("view-up");
            if (manual.isEmpty()) QGraphicsView::mouseReleaseEvent(e);
            else e->accept();
            return;
        }
        e->accept(); sampleEvent(e); writeMark("up");
    }
    void mouseMoveEvent(QMouseEvent *e) override
    {
        if (routeItems) {
            if (e->buttons()&Qt::LeftButton) writeMark("view-move");
            if (!manual.isEmpty()) {
                e->accept();
                if (!(e->buttons() & Qt::LeftButton)) return;
                const auto delta=mapToScene(e->pos())-mapToScene(start);
                if (manual=="manualReuse") reuseItem();
                if (manual=="manualDownReuse" && delta==QPointF(102,56)) writeMark("reusedArrived");
                front->setPos(delta+(manual=="manualJump" ? QPointF(0,12) : QPointF()));
                front->setZValue(1);
                if (manual=="manualSwap") { swap(); spare->setPos(delta); }
                if (manual=="manualProxy") proxy();
                if (manual=="manualMove" && delta==QPointF(102,56)) writeMark("arrived");
                return;
            }
            QGraphicsView::mouseMoveEvent(e);
            return;
        }
        if (e->buttons()&Qt::LeftButton) writeMark("move");
        e->accept();
    }
};

bool isolated()
{
    wchar_t user[256]={},station[200]={},desk[128]={};
    DWORD n=256,bytes=0,active=1;
    BOOL job=FALSE;
    USEROBJECTFLAGS flags={};
    auto wh=GetProcessWindowStation();
    auto dh=GetThreadDesktop(GetCurrentThreadId());
    return GetUserNameW(user,&n) && !_wcsicmp(user,L"LightSpaceAgent") &&
        IsProcessInJob(GetCurrentProcess(),nullptr,&job) && job &&
        GetUserObjectInformationW(wh,UOI_FLAGS,&flags,sizeof(flags),&bytes) && !(flags.dwFlags&WSF_VISIBLE) &&
        GetUserObjectInformationW(wh,UOI_NAME,station,sizeof(station),&bytes) && !_wcsnicmp(station,L"Service-0x",10) &&
        GetUserObjectInformationW(dh,UOI_IO,&active,sizeof(active),&bytes) && !active &&
        GetUserObjectInformationW(dh,UOI_NAME,desk,sizeof(desk),&bytes) && !_wcsnicmp(desk,L"LightSpace_",11);
}
}

int WINAPI WinMain(HINSTANCE,HINSTANCE,LPSTR,int)
{
    if (!isolated()) return 11;
    wchar_t image[1024]={};
    auto n=GetModuleFileNameW(nullptr,image,1024);
    if (!n || n>=1024) return 12;
    if (QFile::exists(QString::fromWCharArray(image)+".skip"))
        qunsetenv("QT_QPA_GENERIC_PLUGINS");
    int argc=1;
    char name[]="FixtureWidget";
    char *argv[]={name,nullptr};
    QApplication app(argc,argv);
    root=QCoreApplication::applicationDirPath()+"/work/";
    QMainWindow main,other;
    main.setWindowTitle("LightSpace Synthetic");
    main.setFixedSize(650,460);
    auto *file=main.menuBar()->addMenu("&File");
    auto *save=file->addAction("&Save");
    save->setShortcut(QKeySequence("Ctrl+S"));
    QObject::connect(save,&QAction::triggered,[]{writeMark("save");});
    file->addAction("&Twins");
    file->addAction("T&wins");
    file->addAction("Salt && Pepper");
    auto *dialog=file->addAction("Test dialog");
    QObject::connect(dialog,&QAction::triggered,[&main](){
        QDialog box(&main);
        box.setWindowTitle("Fixture modal");
        box.setFixedSize(370,180);
        QLineEdit value("Modal draft",&box);
        value.setGeometry(20,25,310,34);
        QPushButton accept("Confirm fixture",&box);
        accept.setGeometry(20,95,165,36);
        QObject::connect(&accept,&QPushButton::clicked,&box,&QDialog::accept);
        QTimer::singleShot(12000,&box,&QDialog::reject);
        if (box.exec()==QDialog::Accepted && value.text()=="Modal result") writeMark("modal");
    });
    auto *shared=file->addAction("Other owner");
    other.addAction(shared);
    auto *tabs=new QTabWidget(&main);
    main.setCentralWidget(tabs);
    auto *page=new QWidget();
    tabs->addTab(page,"First");
    tabs->addTab(new QWidget(),"Second");
    QObject::connect(tabs,&QTabWidget::currentChanged,[](int i){ if (i==1) writeMark("page-changed"); });
    auto *view=new View(page);
    view->setGeometry(20,20,580,266);
    auto *edit=new QLineEdit("Draft",page);
    edit->setAccessibleName("Document");
    edit->setGeometry(20,313,165,32);
    auto *secret=new QLineEdit("PRIVATE-SYNTHETIC-EDIT",page);
    secret->setEchoMode(QLineEdit::Password);
    secret->setGeometry(197,313,180,32);
    auto *masked=new QComboBox(page);
    masked->setEditable(true);
    masked->lineEdit()->setEchoMode(QLineEdit::Password);
    masked->addItem("PRIVATE-SYNTHETIC-COMBO");
    masked->setGeometry(396,313,190,32);
    auto *button=new QToolButton(page);
    button->setText("Fixture toggle");
    button->setAccessibleName("Fixture toggle");
    button->setCheckable(true);
    button->setGeometry(20,356,176,32);
    QObject::connect(button,&QToolButton::clicked,[]{writeMark("tap");});
    auto *actionA=new QAction("Fixture toggle",page);
    auto *actionB=new QAction("Fixture toggle",page);
    actionA->setCheckable(true);
    actionB->setCheckable(true);
    QObject::connect(actionA,&QAction::triggered,[]{writeMark("actionA");});
    QObject::connect(actionB,&QAction::triggered,[]{writeMark("actionB");});
    auto *guard=new QLabel(page);
    guard->setGeometry(button->geometry());
    guard->setText("Synthetic cover");
    guard->hide();
    auto *overlay=new QLabel(page);
    overlay->setGeometry(74,64,23,22);
    overlay->setStyleSheet("background:#a83fcd;");
    overlay->hide();
    auto *deck=new QStackedWidget(page);
    deck->setGeometry(242,356,110,32);
    deck->addWidget(new QLabel("Sheet"));
    deck->addWidget(new QLabel("Sheet"));
    auto *back=new Layer(page,"layer-back");
    auto *front=new Layer(page,"layer-front");
    // Another top-level window in this exact task. It stays entirely on
    // the noninteractive test desktop, never on the input desktop.
    auto *overlap=new QWidget(nullptr,Qt::Window|Qt::FramelessWindowHint);
    overlap->setAttribute(Qt::WA_ShowWithoutActivating);
    overlap->setWindowTitle("Independent layer");
    overlap->setFixedSize(main.size());
    auto *victim=new QPushButton("Other synthetic window",overlap);
    victim->setGeometry(overlap->rect());
    QObject::connect(victim,&QPushButton::clicked,[]{writeMark("stray");});
    QTimer requests;
    QObject::connect(&requests,&QTimer::timeout,[=,&button](){
        QFile in(root+"request");
        if (!in.open(QIODevice::ReadOnly)) return;
        auto request=in.readAll();
        in.close();
        if (!in.remove()) return;
        if (request=="behind" || request=="inFront") {
            overlap->move(page->window()->mapToGlobal(QPoint()));
            overlap->show();
            if (request=="behind") overlap->lower();
            else overlap->raise();
        }
        else if (request=="noOverlap") overlap->hide();
        else if (request=="tab") tabs->setCurrentIndex(1);
        else if (request=="duplicateTab") tabs->addTab(new QWidget(),"&Second");
        else if (request=="removeTab") {
            auto *duplicate=tabs->widget(2);
            tabs->removeTab(2);
            duplicate->deleteLater();
        }
        else if (request=="newRecord") tabs->setTabToolTip(1,"Synthetic document B");
        else if (request=="focusLeft") edit->setFocus();
        else if (request=="focusRight") button->setFocus();
        else if (request=="replacePage") {
            auto *previous=tabs->widget(1);
            tabs->removeTab(1);
            tabs->addTab(new QWidget(),"Second");
            previous->deleteLater();
        }
        else if (request=="reset") {
            tabs->setCurrentIndex(0); guard->hide(); overlay->hide(); page->clearMask(); view->replace=false;
        } else if (request=="overlay") { overlay->show(); overlay->raise(); }
        else if (request=="mask") page->setMask(QRegion(page->rect()).subtracted(QRegion(91,81,3,3)));
        else if (request=="cover") { guard->show(); guard->raise(); }
        else if (request=="stack") deck->setCurrentIndex(1);
        else if (request=="original") deck->setCurrentIndex(0);
        else if (request=="raise") back->raise();
        else if (request=="lower") front->raise();
        else if (request=="objects") view->objects();
        else if (request.startsWith("manual")) view->objects(request);
        else if (request=="otherObject") view->swap();
        else if (request=="proxy") view->proxy();
        else if (request=="transform") view->scale(1.06,1.06);
        else if (request=="changeOnDown") view->swapOnDown=true;
        else if (request=="defaultA" || request=="defaultB") {
            auto *command=request=="defaultA" ? actionA : actionB;
            command->setChecked(button->isChecked());
            button->setDefaultAction(command);
        }
        else if (request=="swapButton") {
            auto *replacement=new QToolButton(page);
            replacement->setGeometry(button->geometry());
            replacement->setText(button->text());
            replacement->setAccessibleName(button->accessibleName());
            replacement->setCheckable(true);
            replacement->setChecked(button->isChecked());
            QObject::connect(replacement,&QToolButton::clicked,[]{writeMark("replacement");});
            button->hide();
            button->deleteLater();
            button=replacement;
            button->show();
        }
        else if (request=="watchPaint") view->watchPaint=true;
        else if (request=="endPaint") view->watchPaint=false;
        else if (request=="scene") view->resetScene();
        else if (request=="afterPress") view->replace=true;
        else qFatal("Unknown test request");
        writeMark("ack");
    });
    requests.start(10);
    main.show();
    return app.exec();
}
