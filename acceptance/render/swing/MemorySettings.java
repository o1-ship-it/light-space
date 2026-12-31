package lightspace.swingqa;

import java.util.LinkedHashMap;
import java.util.Map;
import java.util.prefs.AbstractPreferences;
import java.util.prefs.Preferences;
import java.util.prefs.PreferencesFactory;

// Per-process settings. No calls to the system- or user-registry implementation.
public final class MemorySettings implements PreferencesFactory {
    private final Preferences user = new Node(null, "");
    private final Preferences system = new Node(null, "");

    @Override public Preferences userRoot() { return user; }
    @Override public Preferences systemRoot() { return system; }

    private static final class Node extends AbstractPreferences {
        private final Map<String, String> values = new LinkedHashMap<>();
        private final Map<String, Node> children = new LinkedHashMap<>();

        Node(Node parent, String name) { super(parent, name); }
        @Override protected String getSpi(String key) { return values.get(key); }
        @Override protected void putSpi(String key, String value) { values.put(key, value); }
        @Override protected void removeSpi(String key) { values.remove(key); }
        @Override protected String[] keysSpi() { return values.keySet().toArray(String[]::new); }
        @Override protected String[] childrenNamesSpi() { return children.keySet().toArray(String[]::new); }
        @Override protected Node childSpi(String key) {
            return children.computeIfAbsent(key, n -> new Node(this, n));
        }
        @Override protected void removeNodeSpi() {
            if (parent() instanceof Node parent) parent.children.remove(name(), this);
        }
        @Override protected void syncSpi() {}
        @Override protected void flushSpi() {}
    }
}
