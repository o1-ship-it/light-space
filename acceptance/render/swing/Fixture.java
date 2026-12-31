package lightspace.swingqa;

import java.awt.Canvas;
import java.awt.Color;
import java.awt.Graphics;
import java.awt.image.BufferedImage;
import java.io.IOException;
import java.io.UncheckedIOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.StandardOpenOption;
import javax.imageio.ImageIO;
import javax.imageio.stream.MemoryCacheImageOutputStream;
import javax.swing.JButton;
import javax.swing.JFrame;
import javax.swing.JLayeredPane;
import javax.swing.JPanel;

import static lightspace.swingqa.LightSpaceProbe.Reason.*;
import static lightspace.swingqa.Trial.check;
import static lightspace.swingqa.Trial.step;

// A controlled Swing application and its test oracle, separate from the provider.
final class Fixture {
    private static final int W = 320, H = 208;
    private static final int A = 0x224477, B = 0x773322;
    private static final int NORMAL = 0x28d9a3, PRINT = 0xd92855;
    private static final int LAYER = 0x9461e8, GLASS = 0xf9c850;

    private static native int checkCover(JFrame rear, JFrame front);

    private static void fill(Graphics g, int color, int x, int y, int w, int h) {
        g.setColor(new Color(color));
        g.fillRect(x, y, w, h);
    }

    private static final class Scene extends JPanel implements AutoCloseable {
        final JFrame frame = new JFrame("Swing QA");
        final int color;
        int revision, actions;
        JButton button;
        Runnable onPaint;

        Scene(int color) {
            super(null);
            this.color = color;
            setOpaque(true);
            frame.setUndecorated(true);
            frame.setFocusableWindowState(false);
            frame.setAutoRequestFocus(false);
            frame.setContentPane(this);
            frame.setBounds(64, 64, W, H);
            button = addButton(24);
            JPanel layer = new JPanel();
            layer.setBackground(new Color(LAYER));
            layer.setBounds(180, 48, 64, 64);
            frame.getLayeredPane().add(layer, JLayeredPane.PALETTE_LAYER);
            JPanel glass = new JPanel() {
                @Override public boolean contains(int x, int y) {
                    return x >= 214 && x < 282 && y >= 76 && y < 134;
                }
                @Override protected void paintComponent(Graphics g) {
                    fill(g, GLASS, 214, 76, 68, 58);
                }
            };
            glass.setOpaque(false);
            frame.setGlassPane(glass);
            glass.setVisible(true);
        }

        JButton addButton(int x) {
            JButton b = new JButton("Advance");
            b.setFocusable(false);
            b.setBounds(x, 132, 110, 34);
            b.addActionListener(event -> {
                actions++;
                advance();
            });
            add(b);
            return b;
        }

        void advance() {
            revision++;
            repaint();
        }

        @Override protected void paintComponent(Graphics g) {
            fill(g, color, 0, 0, W, H);
            fill(g, 0xef4646, 0, 0, 20, 20);
            fill(g, 0x4fbfed, W - 20, 0, 20, 20);
            fill(g, 0xeda94f, 0, H - 20, 20, 20);
            fill(g, 0x64ed4f, W - 20, H - 20, 20, 20);
            fill(g, isPaintingForPrint() ? PRINT : NORMAL, 24, 34, 126, 22);
            for (int bit = 0; bit < 8; bit++) {
                int ink = ((revision >> bit) & 1) == 1 ? 0xffffff : 0x111111;
                fill(g, ink, 24 + bit * 16, 72, 12, 18);
            }
            if (onPaint != null) {
                Runnable once = onPaint;
                onPaint = null;
                once.run();
            }
        }

        @Override public void close() { frame.dispose(); }
    }

    private static int rgb(BufferedImage im, int x, int y) {
        return im.getRGB(x * im.getWidth() / W, y * im.getHeight() / H) & 0xffffff;
    }

    private static boolean matches(BufferedImage im, int color, int revision, int mode) {
        if (rgb(im, 10, 10) != 0xef4646 || rgb(im, 310, 10) != 0x4fbfed ||
            rgb(im, 10, 198) != 0xeda94f || rgb(im, 310, 198) != 0x64ed4f ||
            rgb(im, 290, 100) != color || rgb(im, 72, 44) != mode ||
            rgb(im, 194, 60) != LAYER || rgb(im, 224, 94) != GLASS ||
            rgb(im, 264, 116) != GLASS) return false;
        int decoded = 0;
        for (int bit = 0; bit < 8; bit++) {
            int tile = rgb(im, 30 + bit * 16, 81);
            if (tile == 0xffffff) decoded |= 1 << bit;
            else if (tile != 0x111111) return false;
        }
        return decoded == revision;
    }

    private static void expect(String label, LightSpaceProbe.Reason reason, Runnable attempt) {
        step(label);
        try {
            attempt.run();
        } catch (LightSpaceProbe.Refused denied) {
            check("rejected", denied.why == reason);
            return;
        }
        check("rejected", false);
    }

    private static void actions(LightSpaceProbe probe, LightSpaceProbe.Page page, Scene a, Scene b) {
        step("select");
        var paused = page.select();
        probe.pause(true);
        expect("paused_press", PAUSED, paused::commit);
        probe.pause(false);
        expect("replayed_press", USED, paused::commit);
        var stale = page.select();
        a.remove(a.button);
        a.button = a.addButton(24);
        a.frame.validate();
        expect("replaced_press", REPLACED, stale::commit);
        JButton duplicate = a.addButton(158);
        a.frame.validate();
        expect("ambiguous_press", AMBIGUOUS, page::select);
        a.remove(duplicate);
        a.frame.validate();
        a.button.setEnabled(false);
        expect("disabled_press", UNSAFE, page::select);
        a.button.setEnabled(true);
        check("no_action", a.actions == 0 && a.revision == 0 && b.actions == 0);
        step("semantic_press");
        var valid = page.select();
        check("returned", valid.commit());
        expect("used_press", USED, valid::commit);
        check("once", a.actions == 1 && a.revision == 1 && b.actions == 0 && b.revision == 0);
        check("action_pixels", matches(page.render(), A, 1, NORMAL));
    }

    private static void negativeFrames(LightSpaceProbe probe, LightSpaceProbe.Page page, Scene a) {
        a.onPaint = () -> probe.pause(true);
        expect("pause_during_render", PAUSED, page::render);
        probe.pause(false);
        check("paint_callback", a.onPaint == null);
        step("recreate");
        a.frame.dispose();
        a.frame.setVisible(true);
        expect("rebuilt_frame", REBUILT, page::render);
        step("fresh_binding");
        try (var fresh = probe.bind(a.frame)) {
            check("fresh_pixels", matches(fresh.render(), A, 3, NORMAL));
            Canvas surface = new Canvas();
            surface.setBounds(40, 32, 80, 32);
            a.add(surface);
            a.frame.validate();
            check("native_child", surface.isShowing() && !surface.isLightweight());
            expect("heavy_child", HEAVY, fresh::render);
        }
    }

    private static void save(String file, BufferedImage im) {
        try (var out = Files.newOutputStream(Path.of(file), StandardOpenOption.CREATE_NEW,
                        StandardOpenOption.WRITE);
             var buffer = new MemoryCacheImageOutputStream(out)) {
            if (!ImageIO.write(im, "png", buffer)) throw new IOException();
        } catch (IOException e) {
            throw new UncheckedIOException(e);
        }
    }

    static void run(LightSpaceProbe probe) {
        step("create");
        try (Scene a = new Scene(A); Scene b = new Scene(B)) {
            a.frame.setVisible(true);
            b.frame.setLocation(64 + W + 16, 64);
            b.frame.setVisible(true);
            check("separate_buttons", a.button.isShowing() && b.button.isShowing() &&
                    !a.frame.getBounds().intersects(b.frame.getBounds()));
            step("bind_a");
            try (var page = probe.bind(a.frame)) {
                step("initial");
                var initial = page.render();
                check("a_pixels", matches(initial, A, 0, NORMAL));
                actions(probe, page, a, b);

                step("cover");
                b.frame.setLocation(a.frame.getLocation());
                b.frame.setAlwaysOnTop(true);
                check("twins", a.frame.getTitle().equals(b.frame.getTitle()) &&
                        a.frame.getBounds().equals(b.frame.getBounds()));
                Trial.nativeCheck(checkCover(a.frame, b.frame));
                step("bind_b");
                BufferedImage front, latest;
                try (var upper = probe.bind(b.frame)) {
                    front = upper.render();
                    check("b_pixels", matches(front, B, 0, NORMAL));
                    check("wrong_window", !matches(front, A, 0, NORMAL));
                    step("covered_update");
                    a.advance();
                    check("revision_two", matches(page.render(), A, 2, NORMAL));
                    Trial.nativeCheck(checkCover(a.frame, b.frame));
                    a.advance();
                    latest = page.render();
                    Trial.nativeCheck(checkCover(a.frame, b.frame));
                    check("revision_three", matches(latest, A, 3, NORMAL));
                    check("stale_frame", !matches(initial, A, 3, NORMAL));
                    check("front_unchanged", matches(upper.render(), B, 0, NORMAL)
                            && b.revision == 0 && b.actions == 0);
                    step("print_control");
                    var control = new BufferedImage(W, H, BufferedImage.TYPE_INT_ARGB);
                    var graphics = control.createGraphics();
                    try {
                        a.frame.getRootPane().printAll(graphics);
                    } finally {
                        graphics.dispose();
                    }
                    check("print_detected", matches(control, A, 3, PRINT) && !matches(control, A, 3, NORMAL));
                    b.frame.setVisible(false);
                    expect("hidden_frame", HIDDEN, upper::render);
                }
                negativeFrames(probe, page, a);
                check("final_state", a.actions == 1 && a.revision == 3 && b.actions == 0 && b.revision == 0);
                step("evidence");
                save("proof-a.png", initial);
                save("proof-b.png", front);
                save("proof-new.png", latest);
            }
        }
    }
}
