package lightspace.swingqa;

import java.awt.Component;
import java.awt.Container;
import java.awt.EventQueue;
import java.awt.Frame;
import java.awt.Graphics2D;
import java.awt.GraphicsConfiguration;
import java.awt.Rectangle;
import java.awt.event.HierarchyEvent;
import java.awt.event.HierarchyListener;
import java.awt.geom.AffineTransform;
import java.awt.image.BufferedImage;
import java.awt.image.DataBufferInt;
import java.util.ArrayList;
import java.util.List;
import javax.accessibility.AccessibilityProvider;
import javax.accessibility.AccessibleAction;
import javax.accessibility.AccessibleRole;
import javax.swing.JButton;
import javax.swing.JFrame;
import javax.swing.JRootPane;
import javax.swing.SwingUtilities;

// Standard service provider. No knowledge of the synthetic drawing or its expected pixels.
public final class LightSpaceProbe extends AccessibilityProvider {
    private static volatile LightSpaceProbe instance;
    private boolean paused;
    private int paints;

    public LightSpaceProbe() {}
    @Override public String getName() { return "LightSpaceProbe"; }
    @Override public void activate() {
        if (instance != null) throw new IllegalStateException();
        instance = this;
    }
    static LightSpaceProbe active() { return instance; }

    enum Reason { PAUSED, HIDDEN, REBUILT, HEAVY, UNSAFE, AMBIGUOUS, REPLACED, USED }
    static final class Refused extends RuntimeException {
        final Reason why;
        Refused(Reason why) { this.why = why; }
    }

    private static native int checkWindow(JFrame frame, int width, int height);

    private static void require(boolean condition, Reason why) {
        if (!condition) throw new Refused(why);
    }

    private void ready() {
        require(instance == this && EventQueue.isDispatchThread(), Reason.UNSAFE);
        require(!paused, Reason.PAUSED);
    }

    void pause(boolean value) {
        if (!EventQueue.isDispatchThread()) throw new IllegalStateException();
        paused = value;
    }

    private static void walk(Component c, List<JButton> buttons) {
        require(c.isLightweight(), Reason.HEAVY);
        if (c instanceof JButton b) buttons.add(b);
        if (c instanceof Container group) {
            for (Component child : group.getComponents()) walk(child, buttons);
        }
    }

    Page bind(JFrame frame) {
        ready();
        return new Page(frame);
    }

    final class Page implements AutoCloseable {
        private final JFrame frame;
        private final JRootPane root;
        private final Container content;
        private final GraphicsConfiguration device;
        private final AffineTransform scale;
        private final int width, height;
        private boolean invalid;
        private final HierarchyListener lifecycle = e -> {
            if ((e.getChangeFlags() & (HierarchyEvent.DISPLAYABILITY_CHANGED |
                                       HierarchyEvent.SHOWING_CHANGED)) != 0) invalid = true;
        };

        private Page(JFrame window) {
            frame = window;
            root = frame.getRootPane();
            content = frame.getContentPane();
            device = frame.getGraphicsConfiguration();
            scale = device.getDefaultTransform();
            require(scale.getShearX() == 0 && scale.getShearY() == 0 &&
                    scale.getTranslateX() == 0 && scale.getTranslateY() == 0 &&
                    scale.getScaleX() > 0 && scale.getScaleY() > 0, Reason.UNSAFE);
            width = Math.toIntExact(Math.round(root.getWidth() * scale.getScaleX()));
            height = Math.toIntExact(Math.round(root.getHeight() * scale.getScaleY()));
            require(width > 0 && height > 0 && width <= 1600 && height <= 1200, Reason.UNSAFE);
            validate();
            frame.addHierarchyListener(lifecycle);
        }

        @Override public void close() {
            invalid = true;
            frame.removeHierarchyListener(lifecycle);
        }

        private List<JButton> validate() {
            ready();
            require(frame.isShowing() && root.isShowing() &&
                    (frame.getExtendedState() & Frame.ICONIFIED) == 0, Reason.HIDDEN);
            require(!invalid && root == frame.getRootPane() && content == frame.getContentPane(),
                    Reason.REBUILT);
            require(frame.getClass() == JFrame.class && frame.isUndecorated() && frame.isEnabled()
                    && frame.isOpaque() && frame.getOpacity() == 1f && frame.getShape() == null
                    && root.getBounds().equals(new Rectangle(0, 0, frame.getWidth(), frame.getHeight()))
                    && device == frame.getGraphicsConfiguration()
                    && scale.equals(device.getDefaultTransform()), Reason.UNSAFE);
            var buttons = new ArrayList<JButton>();
            for (Component child : frame.getComponents()) walk(child, buttons);
            Trial.nativeCheck(checkWindow(frame, width, height));
            return buttons;
        }

        BufferedImage render() {
            validate();
            if (++paints > 10) throw new IllegalStateException();
            BufferedImage image = new BufferedImage(width, height, BufferedImage.TYPE_INT_ARGB);
            Graphics2D g = image.createGraphics();
            try {
                g.transform(scale);
                g.setClip(0, 0, root.getWidth(), root.getHeight());
                root.paintAll(g);
            } finally {
                g.dispose();
            }
            validate();
            for (int pixel : ((DataBufferInt) image.getRaster().getDataBuffer()).getData()) {
                require((pixel >>> 24) == 255, Reason.UNSAFE);
            }
            return image;
        }

        private JButton unique() {
            List<JButton> buttons = validate();
            require(buttons.size() == 1, Reason.AMBIGUOUS);
            JButton b = buttons.getFirst();
            require(b.getClass() == JButton.class && b.isShowing() && b.isEnabled()
                    && b.getWidth() > 0 && b.getHeight() > 0
                    && b.getVisibleRect().equals(new Rectangle(0, 0, b.getWidth(), b.getHeight()))
                    && "Advance".equals(b.getText()), Reason.UNSAFE);
            var point = SwingUtilities.convertPoint(b, b.getWidth() / 2, b.getHeight() / 2, root);
            require(SwingUtilities.getDeepestComponentAt(root, point.x, point.y) == b, Reason.UNSAFE);
            var context = b.getAccessibleContext();
            require(context.getAccessibleRole() == AccessibleRole.PUSH_BUTTON
                    && "Advance".equals(context.getAccessibleName()), Reason.UNSAFE);
            return b;
        }

        Press select() { return new Press(unique()); }

        final class Press {
            private final JButton target;
            private final javax.swing.ButtonModel model;
            private final AccessibleAction action;
            private boolean used;

            private Press(JButton b) {
                target = b;
                model = b.getModel();
                action = b.getAccessibleContext().getAccessibleAction();
                require(action != null && action.getAccessibleActionCount() == 1, Reason.UNSAFE);
            }

            boolean commit() {
                require(!used, Reason.USED);
                used = true;
                JButton now = unique();
                require(target == now && model == now.getModel() &&
                        action == now.getAccessibleContext().getAccessibleAction(), Reason.REPLACED);
                ready();
                return action.doAccessibleAction(0);
            }
        }
    }
}
