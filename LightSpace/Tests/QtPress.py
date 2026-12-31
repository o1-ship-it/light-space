"""Independent QA only. The fixture records events delivered inside its own Qt tree."""
from pathlib import Path
import os
qt = Path(__file__).parent / "PyQt5" / "Qt5"
dlls = os.add_dll_directory(str(qt / "bin"))
os.environ["QT_QPA_PLATFORM_PLUGIN_PATH"] = str(qt / "plugins" / "platforms")
from PyQt5 import QtCore as C, QtWidgets as W

root = Path(__file__).parent
app = W.QApplication([])
window = W.QWidget()
window.setWindowTitle("Control guard")
window.resize(630, 440)
window.move(60, 50)
log = root / "work" / "press.txt"


class Probe(C.QObject):
    def eventFilter(self, target, event):
        if event.type() == C.QEvent.MouseButtonPress:
            with log.open("a", encoding="utf-8") as out:
                out.write(target.objectName() + "\n")
        return False


def tool(parent, label, y):
    button = W.QToolButton(parent)
    button.setObjectName(label)
    button.setText(label)
    button.setCheckable(True)
    button.setGeometry(30, y, 190, 38)
    return button


group = W.QGroupBox("Tools", window)
group.setGeometry(10, 12, 290, 110)
target = tool(group, "Allowed tool", 40)
blocked = tool(window, "Covered tool", 140)
overlay = W.QGroupBox("Front group", window)
overlay.setObjectName("Overlay")
overlay.setGeometry(20, 125, 230, 92)
overlay.raise_()
first = tool(window, "Same label", 230)
second = tool(window, "Same label", 290)

# Some providers represent layout containers as anonymous buttons. A named
# button is still a leaf. A password under an anonymous parent stays private.
panel = W.QPushButton("", window)
panel.setGeometry(310, 15, 290, 146)
child = W.QPushButton("Panel child", panel)
child.setGeometry(16, 12, 205, 36)
secret = W.QLineEdit(panel)
secret.setGeometry(16, 58, 205, 32)
secret.setEchoMode(W.QLineEdit.Password)
secret.setText("PANEL-SECRET-SYNTHETIC")
combo = W.QComboBox(panel)
combo.setGeometry(16, 98, 222, 32)
combo.setAccessibleName("Model choice")
combo.addItems(["Selected QA model", "Hidden QA model"])
masked_combo = W.QComboBox(window)
masked_combo.setGeometry(310, 310, 210, 40)
masked_combo.setEditable(True)
masked_combo.lineEdit().setEchoMode(W.QLineEdit.Password)
masked_combo.setEditText("COMBO-SECRET-SYNTHETIC")
named = W.QPushButton("Named button", window)
named.setGeometry(310, 180, 290, 120)
excluded = W.QPushButton("Hidden subcommand", named)
excluded.setGeometry(16, 12, 190, 36)

# Only the fixture can move the cover. Acknowledge after processing
# the request so the test cannot race the next accessibility query.
duplicate = tool(window, "Allowed tool", 365)
duplicate.hide()


# Add the field probes only after every timed Qt press check. An ordinary
# invoke and a ValuePattern edit must also survive the second authorization.
field = None
invoke = None
changes = clicks = 0
mask_on_set = False


def field_changed(value):
    global changes
    changes += 1
    if mask_on_set:
        field.setEchoMode(W.QLineEdit.Password)


def invoked():
    global clicks
    clicks += 1


def field_probe(action):
    global field, invoke, changes, clicks, mask_on_set
    if action == "guard-start":
        field = W.QLineEdit(window)
        field.setGeometry(310, 360, 145, 34)
        field.setAccessibleName("Guard field")
        field.textChanged.connect(field_changed)
        field.show()
        invoke = W.QPushButton("Guard action", window)
        invoke.setGeometry(468, 360, 132, 34)
        invoke.clicked.connect(invoked)
        invoke.show()
    elif action == "guard-reset":
        mask_on_set = False
        field.setEchoMode(W.QLineEdit.Normal)
        field.setReadOnly(False)
        field.setText("stable")
        invoke.setText("Guard action")
        changes = clicks = 0
    elif action == "guard-mask":
        field.setEchoMode(W.QLineEdit.Password)
    elif action == "guard-lock":
        field.setReadOnly(True)
    elif action == "guard-change":
        field.setText("changed")
        changes = 0
    elif action == "guard-caption":
        invoke.setText("Changed action")
    elif action == "guard-after":
        mask_on_set = True
    elif action == "guard-status":
        content = {"stable": "initial", "changed": "changed", "verified": "written"}
        value = content.get(field.text(), "other")
        (log.parent / "guard-state.txt").write_text(f"{changes} {clicks} {value}", encoding="utf-8")


def layout():
    global target
    for action in ("hide", "show", "check", "reset", "replace", "duplicate", "single",
                   "guard-start", "guard-reset", "guard-mask", "guard-lock", "guard-change",
                   "guard-caption", "guard-after", "guard-status"):
        request = log.parent / (action + ".request")
        if request.exists():
            try:
                request.unlink()
            except PermissionError:
                # The test client may still have its signal file open.
                continue
            if action.startswith("guard-"):
                field_probe(action)
            elif action == "replace":
                # Same name, same state, same coordinates and sibling position.
                old = target
                old.hide()
                target = tool(group, "Allowed tool", 40)
                target.show()
                old.deleteLater()
            elif action in ("duplicate", "single"):
                duplicate.setVisible(action == "duplicate")
            elif action in ("check", "reset"):
                target.setChecked(action == "check")
            else:
                overlay.setVisible(action == "show")
            if action == "show":
                overlay.raise_()
            (log.parent / (action + ".ack")).touch()


timer = C.QTimer(window)
timer.timeout.connect(layout)
timer.start(20)
probe = Probe()
app.installEventFilter(probe)
window.show()
app.exec_()
