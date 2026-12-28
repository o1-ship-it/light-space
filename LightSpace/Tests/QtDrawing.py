"""Synthetic, offline Qt Widgets application. Invoked only by FixtureQt."""
import sys
import os
from pathlib import Path

sys.stderr = (Path(__file__).parent / "work" / "qt-fixture.txt").open("a", encoding="utf-8", buffering=1)
print("Qt import",file=sys.stderr)
qt = Path(__file__).parent / "PyQt5" / "Qt5"
dlls = os.add_dll_directory(str(qt / "bin"))
os.environ["QT_QPA_PLATFORM_PLUGIN_PATH"] = str(qt / "plugins" / "platforms")
from PyQt5 import QtWidgets as W, QtGui as G, QtCore as C


class Board(W.QWidget):
    def __init__(self):
        super().__init__()
        self.node = C.QPoint(115, 115)
        self.selected = False

    def paintEvent(self, event):
        painter = G.QPainter(self)
        painter.fillRect(self.rect(), G.QColor("#e8f3f2"))
        painter.setBrush(G.QColor("#cb5b2c" if self.selected else "#147d70"))
        painter.setPen(C.Qt.NoPen)
        painter.drawEllipse(self.node, 26, 26)

    def mousePressEvent(self, event):
        self.selected = (event.pos() - self.node).manhattanLength() < 25
        self.update()

    def mouseReleaseEvent(self, event):
        if self.selected:
            self.node = event.pos()
            output.setText("节点位置 %d,%d" % (self.node.x(), self.node.y()))
            self.update()


print("Qt loaded",file=sys.stderr)
C.qInstallMessageHandler(lambda level, context, message: print(message, file=sys.stderr, flush=True))
os.environ["QT_QPA_PLATFORM"] = "windows"
C.QCoreApplication.setLibraryPaths([str(qt / "plugins")])
C.QCoreApplication.setAttribute(C.Qt.AA_UseSoftwareOpenGL)
C.QCoreApplication.setAttribute(C.Qt.AA_DisableHighDpiScaling)
app = W.QApplication(["FixtureQt"])
# Avoid transient Windows style hover and press animations in this pixel test.
app.setStyle("Fusion")
print("Qt application", file=sys.stderr)
form = W.QWidget()
form.setWindowTitle("Qt 5 独立测试")
form.setFixedSize(680, 440)
form.move(70, 60)
entry = W.QLineEdit("未命名", form)
entry.setAccessibleName("节点名称")
entry.setGeometry(25, 20, 300, 40)
apply = W.QPushButton("确认名称", form)
apply.setGeometry(335, 20, 160, 40)
password = W.QLineEdit("PRIVATE-SYNTHETIC", form)
password.setEchoMode(W.QLineEdit.Password)
password.setGeometry(505, 20, 150, 40)
output = W.QLabel("等待操作", form)
output.setGeometry(25, 376, 625, 44)
apply.clicked.connect(lambda: output.setText("已确认 " + entry.text()))
board = Board()
board.setParent(form)
board.setGeometry(25, 80, 630, 285)
print("Qt built",file=sys.stderr)
form.show()
renderer = Path(__file__).parent / "qt_widgets.py"
if renderer.is_file():
    import importlib.util
    spec = importlib.util.spec_from_file_location("qt_widgets", str(renderer))
    adapter = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(adapter)
    bridge = adapter.QtFrames(form)
print("Qt window ready",file=sys.stderr)
app.exec_()
