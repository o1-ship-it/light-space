package lightspace.swingqa;

import java.awt.EventQueue;
import java.awt.GraphicsEnvironment;
import java.awt.Toolkit;
import java.io.BufferedWriter;
import java.io.IOException;
import java.io.OutputStream;
import java.io.UncheckedIOException;
import java.lang.reflect.InvocationTargetException;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.StandardOpenOption;
import java.util.Collections;
import java.util.ServiceLoader;
import javax.accessibility.AccessibilityProvider;

public final class Trial {
    private static BufferedWriter report;
    private static volatile String stage = "startup";

    private static native int guard();

    private static void line(String fixed) {
        try {
            report.write(fixed);
            report.newLine();
            report.flush();
        } catch (IOException e) {
            throw new UncheckedIOException(e);
        }
    }

    static void step(String label) {
        stage = label;
        line("stage=" + label);
    }

    static void check(String label, boolean value) {
        line(label + "=" + value);
        if (!value) throw new AssertionError();
    }

    static void nativeCheck(int result) {
        if (result != 0) {
            line("native_error=" + result);
            throw new IllegalStateException();
        }
    }

    private static void provider() throws Exception {
        step("discovery");
        check("jdk", Runtime.version().feature() == 21);
        check("requested", "LightSpaceProbe".equals(
            System.getProperty("javax.accessibility.assistive_technologies")));
        Path cwd = Path.of("").toAbsolutePath().normalize();
        Path cp = Path.of(System.getProperty("java.class.path")).toAbsolutePath().normalize();
        check("local_classes", cp.equals(cwd.getParent().resolve("SwingProbe.jar")));
        ClassLoader loader = ClassLoader.getSystemClassLoader();
        String spi = "META-INF/services/javax.accessibility.AccessibilityProvider";
        var files = Collections.list(loader.getResources(spi));
        check("one_descriptor", files.size() == 1);
        URL source = files.getFirst();
        check("local_descriptor", "jar".equals(source.getProtocol()) &&
            source.openConnection() instanceof java.net.JarURLConnection desc &&
            "file".equals(desc.getJarFileURL().getProtocol()) &&
            Path.of(desc.getJarFileURL().toURI()).toAbsolutePath().normalize().equals(cp) &&
            spi.equals(desc.getEntryName()));
        var providers = ServiceLoader.load(AccessibilityProvider.class, loader).stream().toList();
        check("one_provider", providers.stream().filter(s -> s.type() == LightSpaceProbe.class).count() == 1 &&
            providers.stream().allMatch(s -> s.type() == LightSpaceProbe.class ||
                ("jdk.accessibility".equals(s.type().getModule().getName()) &&
                 s.type().getModule().getLayer() == ModuleLayer.boot() &&
                 s.type().getName().equals("com.sun.java.accessibility.internal.ProviderImpl"))));
        step("graphics");
        check("headful", !GraphicsEnvironment.isHeadless());
        check("device", GraphicsEnvironment.getLocalGraphicsEnvironment().getDefaultScreenDevice() != null);
        step("toolkit");
        Toolkit.getDefaultToolkit();
        check("activated", LightSpaceProbe.active() != null);
        step("jawt");
        System.loadLibrary("jawt");
    }

    private static int run() throws Exception {
        try (var writer = Files.newBufferedWriter(Path.of("report.txt"), StandardCharsets.US_ASCII,
                StandardOpenOption.CREATE_NEW, StandardOpenOption.WRITE)) {
            report = writer;
            try {
                check("guard", true);
                provider();
                step("dispatch");
                EventQueue.invokeAndWait(() -> {
                    nativeCheck(guard());
                    check("event_thread", EventQueue.isDispatchThread());
                    Fixture.run(LightSpaceProbe.active());
                });
                line("pass=true");
                return 0;
            } catch (Throwable t) {
                if (t instanceof InvocationTargetException && t.getCause() != null) t = t.getCause();
                line("failed_stage=" + stage);
                line("exception=" + t.getClass().getSimpleName());
                if (t instanceof LightSpaceProbe.Refused r) line("rejection=" + r.why.name());
                if (t.getCause() != null) line("cause=" + t.getCause().getClass().getSimpleName());
                line("pass=false");
                return 1;
            }
        }
    }

    public static void main(String[] args) {
        // No toolkit initialization, window creation or file output before this guard.
        int code = 2;
        try {
            if (args.length == 0) {
                code = 3;
                System.load(Path.of("SwingProof.dll").toAbsolutePath().toString());
                code = guard();
                if (code == 0) {
                    code = 4;
                    System.setErr(new java.io.PrintStream(OutputStream.nullOutputStream()));
                    code = run();
                }
            }
        } catch (Throwable ignored) {
            // Preflight and evidence I/O failures have fixed exit codes only.
        }
        System.exit(code);
    }
}
