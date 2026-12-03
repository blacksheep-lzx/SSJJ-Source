import java.io.*;
import java.nio.file.*;
import java.util.*;
import java.util.concurrent.ConcurrentHashMap;
import java.util.regex.*;

public class ProfileManager {
    private static final Map<Path, String> LAST_SAVED_JSON = new ConcurrentHashMap<>();
    public static class WeaponSlot {
        public double storageId;
        public int tid;
        public String codeName;
        public WeaponSlot(double storageId, int tid, String codeName) {
            this.storageId = storageId;
            this.tid = tid;
            this.codeName = codeName;
        }
    }

    public static class BagSlot {
        public WeaponSlot master;
        public WeaponSlot secondary;
        public WeaponSlot closed;
        public WeaponSlot bom1;
        public WeaponSlot bom2 = new WeaponSlot(10000020.0, 20, "flashgrenade");
        public WeaponSlot bom3 = new WeaponSlot(10012020.0, 12020, "smoke");
        public int roleTID = 3;
        public int roleCTID = 4;
    }

    public static class MountSlot {
        public String mountId;
        public String targetId;
        public String subType;

        public MountSlot(String mountId, String targetId, String subType) {
            this.mountId = mountId;
            this.targetId = targetId;
            this.subType = subType;
        }
    }

    public record AvatarAppearance(long storageSkinId, int facadePartId) {}

    public static class Profile {
        boolean persistent = true;
        File profileFile;
        public int selectedBagIndex = 0;
        public int selectedAvatarBagIndex = 0;
        public int defaultAvatar = 3;
        public String defaultCareer = "baofeng";
        public String playerName = "你来时冬至";
        public long lastChangePlayerName = 0L;
        public int team = 1;
        public int lv = 91;
        public int vipLv = 18;
        public int clanId = 1;
        public String clanName = "无端离线战队";
        public int gold = 91;
        public int gp = 91;
        public int gift = 91;
        public int reputationScore = 100;
        public List<BagSlot> bags = new ArrayList<>();
        public Map<Long, Long> equippedSkins = new LinkedHashMap<>(); // weaponStorageId -> skinStorageId
        public Map<Integer, AvatarAppearance> avatarAppearances = new LinkedHashMap<>();
        public Map<Integer, Map<Integer, Long>> avatarParts = new LinkedHashMap<>();
        public Map<Integer, Long> propertyWings = new LinkedHashMap<>();
        public Map<Integer, Integer> envoyAppearances = new LinkedHashMap<>();
        public Map<String, String> userSettings = new LinkedHashMap<>();
        public List<String> killIcons = new ArrayList<>(List.of("defaultkill", "headshot", "defaultkill", "defaultkill"));
        public boolean customInventoryOnly = false;
        public Map<Long, Integer> storageAmounts = new LinkedHashMap<>(); // storageId -> amount override
        public Map<Integer, Integer> equippedPersonalise = new LinkedHashMap<>(); // personalise tid -> equip index
        public int sprayId = 100;
        public String equippedTitle = "";
        public Map<String, MountSlot> mounts = new LinkedHashMap<>(); // mountType|subType -> mounted object
        public int activeMedalLine = 0;
        public WeaponSlot pvpTactical = null;
        public WeaponSlot rpgTactical = null;

        public Profile() {
            for (int i = 0; i < 5; i++) {
                BagSlot bs = new BagSlot();
                bs.master = new WeaponSlot(10000001.0, 1, "m4a1");
                bs.secondary = new WeaponSlot(10000006.0, 6, "deagle");
                bs.closed = new WeaponSlot(10000009.0, 9, "dagger");
                bs.bom1 = new WeaponSlot(10000010.0, 10, "grenade");
                bags.add(bs);
            }
        }
    }

    static File getProfileFile() {
        String configured = System.getProperty("ssjj.profile");
        if (configured != null && !configured.isBlank()) return new File(configured);
        File f1 = new File("../user_profile.json");
        if (f1.exists()) return f1;
        File f2 = new File("user_profile.json");
        if (f2.exists()) return f2;
        File f3 = new File("_work/lobby_host/user_profile.json");
        if (f3.exists()) return f3;
        return f1;
    }

    public static synchronized void save(Profile p) {
        if (!p.persistent) return;
        try {
            StringBuilder sb = new StringBuilder();
            sb.append("{\n");
            sb.append("  \"selectedBagIndex\": ").append(p.selectedBagIndex).append(",\n");
            sb.append("  \"selectedAvatarBagIndex\": ").append(p.selectedAvatarBagIndex).append(",\n");
            sb.append("  \"defaultAvatar\": ").append(p.defaultAvatar).append(",\n");
            sb.append("  \"defaultCareer\": ").append(jsonQuote(p.defaultCareer)).append(",\n");
            sb.append("  \"playerName\": ").append(jsonQuote(p.playerName)).append(",\n");
            sb.append("  \"lastChangePlayerName\": ").append(p.lastChangePlayerName).append(",\n");
            sb.append("  \"team\": ").append(p.team).append(",\n");
            sb.append("  \"lv\": ").append(p.lv).append(",\n");
            sb.append("  \"vipLv\": ").append(p.vipLv).append(",\n");
            sb.append("  \"clanId\": ").append(p.clanId).append(",\n");
            sb.append("  \"clanName\": ").append(jsonQuote(p.clanName != null ? p.clanName : "")).append(",\n");
            sb.append("  \"gold\": ").append(p.gold).append(",\n");
            sb.append("  \"gp\": ").append(p.gp).append(",\n");
            sb.append("  \"gift\": ").append(p.gift).append(",\n");
            sb.append("  \"reputationScore\": ").append(p.reputationScore).append(",\n");
            sb.append("  \"avatarAppearances\": [");
            var appearances = new StringJoiner(", ");
            for (var entry : p.avatarAppearances.entrySet()) {
                AvatarAppearance appearance = entry.getValue();
                appearances.add("{\"roleId\": " + entry.getKey() + ", \"storageSkinId\": "
                    + appearance.storageSkinId() + ", \"facadePartId\": " + appearance.facadePartId() + "}");
            }
            sb.append(appearances).append("],\n");
            var parts = new StringJoiner(", ");
            p.avatarParts.forEach((role, slots) -> slots.forEach((slot, storage) ->
                parts.add("{\"roleId\": " + role + ", \"slot\": " + slot + ", \"storageId\": " + storage + "}")));
            sb.append("  \"avatarParts\": [").append(parts).append("],\n");
            var wings = new StringJoiner(", ");
            p.propertyWings.forEach((role, storage) -> wings.add("{\"roleId\": " + role + ", \"storageId\": " + storage + "}"));
            sb.append("  \"propertyWings\": [").append(wings).append("],\n");
            var envoy = new StringJoiner(", ");
            p.envoyAppearances.forEach((role, appearance) -> envoy.add("{\"roleId\": " + role + ", \"appearanceId\": " + appearance + "}"));
            sb.append("  \"envoyAppearances\": [").append(envoy).append("],\n");
            var killIcons = new StringJoiner(", ");
            for (String icon : normalizedKillIcons(p.killIcons)) killIcons.add(jsonQuote(icon));
            sb.append("  \"killIcons\": [").append(killIcons).append("],\n");
            var settings = new StringJoiner(", ");
            p.userSettings.forEach((name, value) -> settings.add(jsonQuote(name) + ": " + jsonQuote(value)));
            sb.append("  \"userSettings\": {").append(settings).append("},\n");
            sb.append("  \"bags\": [\n");
            for (int i = 0; i < p.bags.size(); i++) {
                BagSlot b = p.bags.get(i);
                sb.append("    {\n");
                sb.append("      \"roleTID\": ").append(b.roleTID).append(",\n");
                sb.append("      \"roleCTID\": ").append(b.roleCTID).append(",\n");
                sb.append("      \"master\": ").append(formatSlot(b.master)).append(",\n");
                sb.append("      \"secondary\": ").append(formatSlot(b.secondary)).append(",\n");
                sb.append("      \"closed\": ").append(formatSlot(b.closed)).append(",\n");
                sb.append("      \"bom1\": ").append(formatSlot(b.bom1)).append(",\n");
                sb.append("      \"bom2\": ").append(formatSlot(b.bom2)).append(",\n");
                sb.append("      \"bom3\": ").append(formatSlot(b.bom3)).append("\n");
                sb.append("    }").append(i < p.bags.size() - 1 ? "," : "").append("\n");
            }
            sb.append("  ],\n");
            sb.append("  \"equippedSkins\": {\n");
            int sIdx = 0;
            for (var e : p.equippedSkins.entrySet()) {
                sb.append("    \"").append(e.getKey()).append("\": ").append(e.getValue());
                if (++sIdx < p.equippedSkins.size()) sb.append(",");
                sb.append("\n");
            }
            sb.append("  },\n");
            sb.append("  \"customInventoryOnly\": ").append(p.customInventoryOnly).append(",\n");
            sb.append("  \"storageAmounts\": {\n");
            int aIdx = 0;
            for (var e : p.storageAmounts.entrySet()) {
                sb.append("    \"").append(e.getKey()).append("\": ").append(e.getValue());
                if (++aIdx < p.storageAmounts.size()) sb.append(",");
                sb.append("\n");
            }
            sb.append("  },\n");
            sb.append("  \"equippedPersonalise\": {\n");
            int pIdx = 0;
            for (var e : p.equippedPersonalise.entrySet()) {
                sb.append("    \"").append(e.getKey()).append("\": ").append(e.getValue());
                if (++pIdx < p.equippedPersonalise.size()) sb.append(",");
                sb.append("\n");
            }
            sb.append("  },\n");
            sb.append("  \"sprayId\": ").append(Math.max(1, p.sprayId)).append(",\n");
            sb.append("  \"activeMedalLine\": ").append(p.activeMedalLine).append(",\n");
            sb.append("  \"pvpTactical\": ").append(formatSlot(p.pvpTactical)).append(",\n");
            sb.append("  \"rpgTactical\": ").append(formatSlot(p.rpgTactical)).append(",\n");
            sb.append("  \"equippedTitle\": ").append(jsonQuote(p.equippedTitle)).append(",\n");
            sb.append("  \"mounts\": {\n");
            int mIdx = 0;
            for (var e : p.mounts.entrySet()) {
                MountSlot mount = e.getValue();
                sb.append("    ").append(jsonQuote(e.getKey())).append(": {\"mountId\": ")
                  .append(jsonQuote(mount.mountId)).append(", \"targetId\": ")
                  .append(jsonQuote(mount.targetId)).append(", \"subType\": ")
                  .append(jsonQuote(mount.subType)).append("}");
                if (++mIdx < p.mounts.size()) sb.append(",");
                sb.append("\n");
            }
            sb.append("  }\n");
            sb.append("}\n");
            File target = p.profileFile != null ? p.profileFile : getProfileFile();
            java.nio.file.Path dst = target.toPath().toAbsolutePath().normalize();
            String json = sb.toString();
            if (json.equals(LAST_SAVED_JSON.get(dst)) && Files.exists(dst)) {
                return;
            }
            java.nio.file.Path dir = dst.getParent();
            if (dir != null) Files.createDirectories(dir);
            // 原子写：临时文件 -> 原子 rename。
            // 原实现在目标文件上直接截断覆盖，进程被杀会留下半截 JSON，
            // 下次 load() 静默回落默认值 —— 表现为"存档悄悄回档"。
            java.nio.file.Path tmp = Files.createTempFile(dir, "user_profile", ".tmp");
            try {
                Files.writeString(tmp, json, java.nio.charset.StandardCharsets.UTF_8);
                // 保留上一版，便于人工回滚
                if (Files.exists(dst)) {
                    try {
                        Files.copy(dst, dst.resolveSibling(dst.getFileName() + ".prev"),
                                java.nio.file.StandardCopyOption.REPLACE_EXISTING);
                    } catch (Exception ignore) {}
                }
                try {
                    Files.move(tmp, dst, java.nio.file.StandardCopyOption.REPLACE_EXISTING,
                            java.nio.file.StandardCopyOption.ATOMIC_MOVE);
                } catch (java.nio.file.AtomicMoveNotSupportedException ame) {
                    Files.move(tmp, dst, java.nio.file.StandardCopyOption.REPLACE_EXISTING);
                }
            } finally {
                try { Files.deleteIfExists(tmp); } catch (Exception ignore) {}
            }
            LAST_SAVED_JSON.put(dst, json);
            System.out.println("[ProfileManager] Saved user_profile.json to " + dst);
        } catch (Exception e) {
            // 存档失败必须可见：原来只 printStackTrace，失败后流程继续跑默认值
            System.out.println("[ProfileManager][FATAL] save FAILED, profile NOT persisted: " + e);
            e.printStackTrace();
        }
    }

    static List<String> normalizedKillIcons(List<String> icons) {
        List<String> defaults = List.of("defaultkill", "headshot", "defaultkill", "defaultkill");
        var result = new ArrayList<String>(4);
        for (int i = 0; i < 4; i++) {
            String value = icons != null && i < icons.size() ? icons.get(i) : null;
            value = value == null ? "" : value.trim();
            result.add(!value.isEmpty() && value.length() <= 64 ? value : defaults.get(i));
        }
        return result;
    }

    private static String formatSlot(WeaponSlot ws) {
        if (ws == null) return "null";
        return String.format(Locale.ROOT, "{\"storageId\": %.1f, \"tid\": %d, \"codeName\": \"%s\"}",
            ws.storageId, ws.tid, ws.codeName);
    }

    private static String jsonQuote(String value) {
        StringBuilder out = new StringBuilder("\"");
        for (int i = 0; i < value.length(); i++) {
            char c = value.charAt(i);
            switch (c) {
                case '\\': out.append("\\\\"); break;
                case '"': out.append("\\\""); break;
                case '\n': out.append("\\n"); break;
                case '\r': out.append("\\r"); break;
                case '\t': out.append("\\t"); break;
                default: out.append(c);
            }
        }
        return out.append('"').toString();
    }

    private static String jsonUnquote(String value) {
        StringBuilder out = new StringBuilder();
        for (int i = 0; i < value.length(); i++) {
            char c = value.charAt(i);
            if (c == '\\' && i + 1 < value.length()) {
                char next = value.charAt(++i);
                switch (next) {
                    case 'n': out.append('\n'); break;
                    case 'r': out.append('\r'); break;
                    case 't': out.append('\t'); break;
                    default: out.append(next);
                }
            } else {
                out.append(c);
            }
        }
        return out.toString();
    }

    public static synchronized Profile load() {
        return load(getProfileFile(), null);
    }

    static File localSecondProfileFile() {
        File primary = getProfileFile().getAbsoluteFile();
        return new File(primary.getParentFile(), "user_profile_local_2.json");
    }

    public static synchronized Profile load(File f, String defaultName) {
        Profile p = new Profile();
        p.profileFile = f;
        if (defaultName != null) p.playerName = defaultName;
        if (!f.exists()) {
            save(p);
            return p;
        }
        try {
            String json = Files.readString(f.toPath(), java.nio.charset.StandardCharsets.UTF_8);
            Matcher m = Pattern.compile("\"selectedBagIndex\"\\s*:\\s*(\\d+)").matcher(json);
            if (m.find()) p.selectedBagIndex = Integer.parseInt(m.group(1));

            m = Pattern.compile("\"selectedAvatarBagIndex\"\\s*:\\s*(\\d+)").matcher(json);
            if (m.find()) p.selectedAvatarBagIndex = Math.min(1, Integer.parseInt(m.group(1)));

            m = Pattern.compile("\"defaultAvatar\"\\s*:\\s*(\\d+)").matcher(json);
            if (m.find()) p.defaultAvatar = Integer.parseInt(m.group(1));

            m = Pattern.compile("\"defaultCareer\"\\s*:\\s*\"([^\"]+)\"").matcher(json);
            if (m.find()) p.defaultCareer = m.group(1);

            m = Pattern.compile("\"playerName\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"").matcher(json);
            if (m.find()) p.playerName = jsonUnquote(m.group(1));

            m = Pattern.compile("\"lastChangePlayerName\"\\s*:\\s*(\\d+)").matcher(json);
            if (m.find()) p.lastChangePlayerName = Long.parseLong(m.group(1));

            m = Pattern.compile("\"team\"\\s*:\\s*(\\d+)").matcher(json);
            if (m.find()) p.team = Integer.parseInt(m.group(1));

            m = Pattern.compile("\"lv\"\\s*:\\s*(\\d+)").matcher(json);
            if (m.find()) p.lv = Math.max(1, Math.min(100, Integer.parseInt(m.group(1))));

            m = Pattern.compile("\"vipLv\"\\s*:\\s*(\\d+)").matcher(json);
            if (m.find()) p.vipLv = Math.max(0, Math.min(18, Integer.parseInt(m.group(1))));

            m = Pattern.compile("\"clanId\"\\s*:\\s*(\\d+)").matcher(json);
            if (m.find()) p.clanId = Math.max(0, Integer.parseInt(m.group(1)));

            m = Pattern.compile("\"clanName\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"").matcher(json);
            if (m.find()) p.clanName = jsonUnquote(m.group(1));

            m = Pattern.compile("\"gold\"\\s*:\\s*(\\d+)").matcher(json);
            if (m.find()) p.gold = Math.max(0, Integer.parseInt(m.group(1)));

            m = Pattern.compile("\"gp\"\\s*:\\s*(\\d+)").matcher(json);
            if (m.find()) p.gp = Math.max(0, Integer.parseInt(m.group(1)));

            m = Pattern.compile("\"gift\"\\s*:\\s*(\\d+)").matcher(json);
            if (m.find()) p.gift = Math.max(0, Integer.parseInt(m.group(1)));

            m = Pattern.compile("\"reputationScore\"\\s*:\\s*(\\d+)").matcher(json);
            if (m.find()) p.reputationScore = Math.max(0, Math.min(100, Integer.parseInt(m.group(1))));

            int appearancesKey = json.indexOf("\"avatarAppearances\"");
            if (appearancesKey >= 0) {
                int start = json.indexOf('[', appearancesKey);
                if (start >= 0) {
                    Pattern appearanceFields = Pattern.compile("\"roleId\"\\s*:\\s*(\\d+)\\s*,\\s*"
                        + "\"storageSkinId\"\\s*:\\s*(\\d+)\\s*,\\s*\"facadePartId\"\\s*:\\s*(\\d+)");
                    for (String appearance : extractArrayObjects(json, start)) {
                        Matcher fields = appearanceFields.matcher(appearance);
                        if (fields.find()) p.avatarAppearances.put(Integer.parseInt(fields.group(1)),
                            new AvatarAppearance(Long.parseLong(fields.group(2)), Integer.parseInt(fields.group(3))));
                    }
                }
            }
            int avatarPartsKey = json.indexOf("\"avatarParts\"");
            if (avatarPartsKey >= 0) {
                int start = json.indexOf('[', avatarPartsKey);
                if (start >= 0) {
                    var partFields = Pattern.compile("\"roleId\"\\s*:\\s*(\\d+)\\s*,\\s*"
                        + "\"slot\"\\s*:\\s*(\\d+)\\s*,\\s*\"storageId\"\\s*:\\s*(\\d+)");
                    for (String part : extractArrayObjects(json, start)) {
                        var fields = partFields.matcher(part);
                        if (fields.find()) {
                            p.avatarParts.computeIfAbsent(Integer.parseInt(fields.group(1)), id -> new LinkedHashMap<>())
                                .put(Integer.parseInt(fields.group(2)), Long.parseLong(fields.group(3)));
                        }
                    }
                }
            }
            int propertyWingsKey = json.indexOf("\"propertyWings\"");
            if (propertyWingsKey >= 0) {
                int start = json.indexOf('[', propertyWingsKey);
                if (start >= 0) {
                    var fieldsPattern = Pattern.compile("\"roleId\"\\s*:\\s*(\\d+)\\s*,\\s*\"storageId\"\\s*:\\s*(\\d+)");
                    for (String wing : extractArrayObjects(json, start)) {
                        Matcher fields = fieldsPattern.matcher(wing);
                        if (fields.find()) p.propertyWings.put(Integer.parseInt(fields.group(1)), Long.parseLong(fields.group(2)));
                    }
                }
            }
            int envoyAppearancesKey = json.indexOf("\"envoyAppearances\"");
            if (envoyAppearancesKey >= 0) {
                int start = json.indexOf('[', envoyAppearancesKey);
                if (start >= 0) {
                    var fieldsPattern = Pattern.compile("\"roleId\"\\s*:\\s*(\\d+)\\s*,\\s*\"appearanceId\"\\s*:\\s*(\\d+)");
                    for (String appearance : extractArrayObjects(json, start)) {
                        Matcher fields = fieldsPattern.matcher(appearance);
                        if (fields.find()) p.envoyAppearances.put(Integer.parseInt(fields.group(1)), Integer.parseInt(fields.group(2)));
                    }
                }
            }
            Matcher killIcons = Pattern.compile("\"killIcons\"\\s*:\\s*\\[([^\\]]*)\\]").matcher(json);
            if (killIcons.find()) {
                Matcher icon = Pattern.compile("\"((?:\\\\.|[^\"\\\\])*)\"").matcher(killIcons.group(1));
                var parsedIcons = new ArrayList<String>();
                while (icon.find() && parsedIcons.size() < 4) parsedIcons.add(jsonUnquote(icon.group(1)));
                if (!parsedIcons.isEmpty()) p.killIcons = normalizedKillIcons(parsedIcons);
            }
            Matcher settings = Pattern.compile("\"userSettings\"\\s*:\\s*\\{((?:[^\"}]|\"(?:\\\\.|[^\"\\\\])*\")*)\\}").matcher(json);
            if (settings.find()) {
                Matcher field = Pattern.compile("\"([a-zA-Z0-9_]+)\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"").matcher(settings.group(1));
                while (field.find()) p.userSettings.put(field.group(1), jsonUnquote(field.group(2)));
            }

            // Parse each bag as a balanced JSON object. Slot objects contain commas,
            // so splitting their values at the first comma drops weapon data.
            int bagsKey = json.indexOf("\"bags\"");
            int bagsStart = bagsKey < 0 ? -1 : json.indexOf('[', bagsKey);
            List<String> bagObjects = bagsStart < 0 ? List.of() : extractArrayObjects(json, bagsStart);
            for (int bagIdx = 0; bagIdx < bagObjects.size() && bagIdx < p.bags.size(); bagIdx++) {
                String bagJson = bagObjects.get(bagIdx);
                Matcher roleTid = Pattern.compile("\"roleTID\"\\s*:\\s*(\\d+)").matcher(bagJson);
                Matcher roleCtid = Pattern.compile("\"roleCTID\"\\s*:\\s*(\\d+)").matcher(bagJson);
                if (!roleTid.find() || !roleCtid.find()) continue;
                BagSlot bs = p.bags.get(bagIdx);
                bs.roleTID = Integer.parseInt(roleTid.group(1));
                bs.roleCTID = Integer.parseInt(roleCtid.group(1));
                bs.master = parseSlotField(bagJson, "master");
                bs.secondary = parseSlotField(bagJson, "secondary");
                bs.closed = parseSlotField(bagJson, "closed");
                bs.bom1 = parseSlotField(bagJson, "bom1");
                if (bagJson.contains("\"bom2\"")) bs.bom2 = parseSlotField(bagJson, "bom2");
                if (bagJson.contains("\"bom3\"")) bs.bom3 = parseSlotField(bagJson, "bom3");
            }

            // Parse equippedSkins
            Matcher sm = Pattern.compile("\"equippedSkins\"\\s*:\\s*\\{([^}]*)\\}", Pattern.DOTALL).matcher(json);
            if (sm.find()) {
                String skinsBlock = sm.group(1);
                Matcher pairMatcher = Pattern.compile("\"(\\d+)\"\\s*:\\s*(\\d+)").matcher(skinsBlock);
                while (pairMatcher.find()) {
                    long wId = Long.parseLong(pairMatcher.group(1));
                    long sId = Long.parseLong(pairMatcher.group(2));
                    p.equippedSkins.put(wId, sId);
                }
            }

            Matcher cm = Pattern.compile("\"customInventoryOnly\"\\s*:\\s*(true|false)").matcher(json);
            if (cm.find()) p.customInventoryOnly = Boolean.parseBoolean(cm.group(1));

            Matcher am = Pattern.compile("\"storageAmounts\"\\s*:\\s*\\{([^}]*)\\}", Pattern.DOTALL).matcher(json);
            if (am.find()) {
                Matcher pairMatcher = Pattern.compile("\"(\\d+)\"\\s*:\\s*(\\d+)").matcher(am.group(1));
                while (pairMatcher.find()) {
                    p.storageAmounts.put(Long.parseLong(pairMatcher.group(1)), Integer.parseInt(pairMatcher.group(2)));
                }
            }

            Matcher pm = Pattern.compile("\"equippedPersonalise\"\\s*:\\s*\\{([^}]*)\\}", Pattern.DOTALL).matcher(json);
            if (pm.find()) {
                Matcher pairMatcher = Pattern.compile("\"(\\d+)\"\\s*:\\s*(\\d+)").matcher(pm.group(1));
                while (pairMatcher.find()) {
                    p.equippedPersonalise.put(Integer.parseInt(pairMatcher.group(1)), Integer.parseInt(pairMatcher.group(2)));
                }
            }

            m = Pattern.compile("\"sprayId\"\\s*:\\s*(\\d+)").matcher(json);
            if (m.find()) p.sprayId = Math.max(1, Integer.parseInt(m.group(1)));

            p.pvpTactical = parseSlotField(json, "pvpTactical");
            p.rpgTactical = parseSlotField(json, "rpgTactical");

            m = Pattern.compile("\"activeMedalLine\"\\s*:\\s*(\\d+)").matcher(json);
            if (m.find()) p.activeMedalLine = Integer.parseInt(m.group(1));

            m = Pattern.compile("\"equippedTitle\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"").matcher(json);
            if (m.find()) p.equippedTitle = jsonUnquote(m.group(1));

            Matcher mm = Pattern.compile("\"mounts\"\\s*:\\s*\\{([\\s\\S]*?)\\n\\s*\\}").matcher(json);
            if (mm.find()) {
                Matcher mountMatcher = Pattern.compile("\"([^\"]+)\"\\s*:\\s*\\{\\s*\"mountId\"\\s*:\\s*\"([^\"]*)\"\\s*,\\s*\"targetId\"\\s*:\\s*\"([^\"]*)\"\\s*,\\s*\"subType\"\\s*:\\s*\"([^\"]*)\"\\s*\\}").matcher(mm.group(1));
                while (mountMatcher.find()) {
                    p.mounts.put(jsonUnquote(mountMatcher.group(1)), new MountSlot(
                        jsonUnquote(mountMatcher.group(2)), jsonUnquote(mountMatcher.group(3)), jsonUnquote(mountMatcher.group(4))));
                }
            }
            System.out.println("[ProfileManager] Loaded user_profile.json from " + f.getAbsolutePath() + " (selectedBag=" + p.selectedBagIndex + ", avatar=" + p.defaultAvatar + ", skins=" + p.equippedSkins.size() + ", personalise=" + p.equippedPersonalise.size() + ", mounts=" + p.mounts.size() + ")");
        } catch (Exception e) {
            e.printStackTrace();
        }
        return p;
    }

    private static List<String> extractArrayObjects(String json, int arrayStart) {
        List<String> objects = new ArrayList<>();
        int depth = 0;
        int objectStart = -1;
        boolean inString = false;
        boolean escaped = false;
        for (int i = arrayStart + 1; i < json.length(); i++) {
            char c = json.charAt(i);
            if (inString) {
                if (escaped) escaped = false;
                else if (c == '\\') escaped = true;
                else if (c == '"') inString = false;
                continue;
            }
            if (c == '"') {
                inString = true;
            } else if (c == '{') {
                if (depth == 0) objectStart = i;
                depth++;
            } else if (c == '}') {
                depth--;
                if (depth == 0 && objectStart >= 0) {
                    objects.add(json.substring(objectStart, i + 1));
                    objectStart = -1;
                }
            } else if (c == ']' && depth == 0) {
                break;
            }
        }
        return objects;
    }

    private static WeaponSlot parseSlotField(String object, String field) {
        Matcher matcher = Pattern.compile("\"" + Pattern.quote(field) + "\"\\s*:\\s*(null|\\{[^}]*\\})").matcher(object);
        return matcher.find() ? parseSlot(matcher.group(1)) : null;
    }

    private static WeaponSlot parseSlot(String s) {
        if (s == null || s.trim().equals("null") || s.trim().isEmpty()) return null;
        try {
            Matcher mSid = Pattern.compile("\"storageId\"\\s*:\\s*([0-9.]+)").matcher(s);
            Matcher mTid = Pattern.compile("\"tid\"\\s*:\\s*(\\d+)").matcher(s);
            Matcher mCode = Pattern.compile("\"codeName\"\\s*:\\s*\"([^\"]+)\"").matcher(s);
            if (mSid.find() && mTid.find() && mCode.find()) {
                return new WeaponSlot(Double.parseDouble(mSid.group(1)), Integer.parseInt(mTid.group(1)), mCode.group(1));
            }
        } catch (Exception e) {}
        return null;
    }
}
