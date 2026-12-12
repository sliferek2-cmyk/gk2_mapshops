using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace GK2.CityShopMarkers
{
    [BepInPlugin(Guid, "GK2 City Shop Markers", Version)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Guid = "pl.mapshops.gk2";
        public const string Version = "0.1.3";
        private const string GameHash = "7f8170ceee77ca3750aae1532a989f696742ecccb16491090dffb3f52099dfa4";
        private static Plugin instance;
        private Harmony harmony;
        private ConfigEntry<bool> enabledConfig;
        private ConfigEntry<float> markerSize;
        private ConfigEntry<bool> tooltipConfig;
        private ConfigEntry<string> iconOverrides;
        private readonly HashSet<string> reportedShops = new HashSet<string>();
        private Component activeMap;
        private RectTransform root, viewport;
        private readonly List<Marker> markers = new List<Marker>();
        private readonly Dictionary<string, Sprite> generated = new Dictionary<string, Sprite>();
        private readonly List<Texture2D> textures = new List<Texture2D>();
        private bool dirty = true;
        private float retryAt;
        private Type mainType, guiType, localeType;
        private FieldInfo buildingField;
        private MethodInfo localize;

        private sealed class Marker
        {
            public RectTransform Rect;
            public string Label;
        }

        private void Awake()
        {
            enabledConfig = Config.Bind("Ogolne", "Wlaczony", true, "Pokazuj odbudowane sklepy na mapie.");
            markerSize = Config.Bind("Mapa", "RozmiarIkony", 16f, new ConfigDescription("Rozmiar ikony w jednostkach mapy (nowa opcja od 0.1.2).", new AcceptableValueRange<float>(10f, 40f)));
            iconOverrides = Config.Bind("Mapa", "PrzypisaniaIkon", "", "Opcjonalnie: dokladny identyfikator budynku lub sprzedawcy=rodzaj;np. id=fish;id2=medicine. Rodzaje: fish, medicine, potion, bread, beer, anvil, shirt, gem, ring, chair, carrot, meat, book, wood, stone, market, flower, bag, scroll, bricks, barrel.");
            tooltipConfig = Config.Bind("Mapa", "Podpowiedz", true, "Pokazuj nazwe i poziom sklepu pod kursorem.");
            try
            {
                string dll = Path.Combine(Paths.GameRootPath, "GraveyardKeeper2_Data", "Managed", "Assembly-CSharp.dll");
                using (var stream = File.OpenRead(dll))
                using (var sha = SHA256.Create())
                {
                    if (!String.Equals(BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", ""), GameHash, StringComparison.OrdinalIgnoreCase))
                    {
                        Logger.LogWarning("City Shop Markers NIEAKTYWNY: niezgodny SHA256 gry.");
                        return;
                    }
                }
                Type map = RequireType("MapPageWidget");
                Type town = RequireType("TownSystem");
                mainType = RequireType("MainGame");
                guiType = RequireType("GUIElements");
                buildingField = AccessTools.Field(RequireType("WgoData"), "townBuildingWgoComponent");
                if (buildingField == null) throw new MissingFieldException("WgoData.townBuildingWgoComponent");
                localeType = AccessTools.TypeByName("LazyBearTechnology.LLBase");
                if (localeType != null) localize = AccessTools.Method(localeType, "L", new Type[] { typeof(string) });
                instance = this;
                harmony = new Harmony(Guid);
                Patch(map, "Redraw", "MapRedrawn");
                Patch(map, "OnEnable", "MapEnabled");
                Patch(map, "OnDisable", "MapDisabled");
                Patch(map, "Update", "MapUpdated");
                Patch(town, "CreateTownBuildingOnWgo", "TownChanged");
                Logger.LogInfo("City Shop Markers " + Version + ": aktywny; zgodny SHA256");
            }
            catch (Exception ex)
            {
                if (harmony != null) harmony.UnpatchSelf();
                instance = null;
                Logger.LogError("City Shop Markers NIEAKTYWNY: " + ex);
            }
        }

        private static Type RequireType(string name)
        {
            Type t = AccessTools.TypeByName(name);
            if (t == null) throw new TypeLoadException(name);
            return t;
        }

        private void Patch(Type t, string original, string postfix)
        {
            MethodInfo target = AccessTools.Method(t, original);
            MethodInfo hook = AccessTools.Method(typeof(Plugin), postfix);
            if (target == null || hook == null) throw new MissingMethodException(t.FullName, original);
            harmony.Patch(target, postfix: new HarmonyMethod(hook));
        }

        private static void MapRedrawn(Component __instance)
        {
            if (instance != null) { instance.dirty = true; instance.retryAt = 0f; instance.RefreshIfNeeded(__instance); }
        }
        private static void MapEnabled(Component __instance)
        {
            if (instance != null) { instance.dirty = true; instance.retryAt = 0f; }
        }
        private static void MapDisabled(Component __instance)
        {
            if (instance != null && instance.activeMap == __instance) instance.Clear();
        }
        private static void MapUpdated(Component __instance)
        {
            if (instance != null) instance.RefreshIfNeeded(__instance);
        }
        private static void TownChanged()
        {
            if (instance != null) { instance.dirty = true; instance.retryAt = 0f; }
        }

        // HarmonyX logs a warning when a property does not exist, even if a
        // field of the same name is present. Resolve metadata quietly and cache
        // it, without suppressing genuine Harmony or game errors globally.
        private static readonly Dictionary<Type, Dictionary<string, MemberInfo>> ReadCache =
            new Dictionary<Type, Dictionary<string, MemberInfo>>();

        private static MemberInfo ResolveReadableMember(Type t, string name)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic |
                BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            // Keep the original property-first precedence, including base types.
            for (Type current = t; current != null; current = current.BaseType)
            {
                foreach (PropertyInfo p in current.GetProperties(flags))
                    if (p.Name == name && p.GetIndexParameters().Length == 0 &&
                        p.GetGetMethod(true) != null)
                        return p;
            }
            for (Type current = t; current != null; current = current.BaseType)
            {
                FieldInfo f = current.GetField(name, flags);
                if (f != null) return f;
            }
            return null;
        }

        private static object Read(object target, string name)
        {
            if (target == null) return null;
            Type t = target as Type;
            object receiver = null;
            if (t == null) { t = target.GetType(); receiver = target; }
            Dictionary<string, MemberInfo> members;
            if (!ReadCache.TryGetValue(t, out members))
            {
                members = new Dictionary<string, MemberInfo>(StringComparer.Ordinal);
                ReadCache.Add(t, members);
            }
            MemberInfo member;
            if (!members.TryGetValue(name, out member))
            {
                member = ResolveReadableMember(t, name);
                members.Add(name, member);
            }
            PropertyInfo p = member as PropertyInfo;
            if (p != null) return p.GetValue(receiver, null);
            FieldInfo f = member as FieldInfo;
            if (f != null) return f.GetValue(receiver);
            return null;
        }
        private static string Str(object target, string name)
        {
            return Convert.ToString(Read(target, name)) ?? "";
        }
        private static IEnumerable Items(object obj)
        {
            return obj as IEnumerable ?? new object[0];
        }

        private void RefreshIfNeeded(Component map)
        {
            if (map == null || !map.gameObject.activeInHierarchy) return;
            if (!enabledConfig.Value)
            {
                if (root != null) Clear();
                return;
            }
            if (activeMap == map && root != null && !dirty) return;
            if (Time.unscaledTime < retryAt) return;
            retryAt = Time.unscaledTime + 1f;
            try
            {
                var mapRect = Read(map, "mapRect") as RectTransform;
                var scroll = Read(map, "scrollRect") as ScrollRect;
                object main = Read(mainType, "Instance");
                object save = Read(main, "GameSave");
                object world = Read(save, "WorldData");
                object gui = Read(guiType, "Instance");
                var min = Read(gui, "WorldMin") as Transform;
                var max = Read(gui, "WorldMax") as Transform;
                if (mapRect == null || min == null || max == null || world == null || scroll == null || scroll.viewport == null) return;
                Vector3 a = min.position, b = max.position;
                if (a.x == b.x || a.z == b.z || mapRect.sizeDelta.x <= 0f || mapRect.sizeDelta.y <= 0f) return;
                var scenes = Read(world, "gameSceneDataList") as IEnumerable;
                if (scenes == null) throw new MissingFieldException("WorldData.gameSceneDataList");
                Clear();
                activeMap = map;
                viewport = scroll.viewport;
                root = NewRect("GK2 City Shop Markers", mapRect, Vector2.zero, Vector2.zero);
                var seen = new HashSet<object>();
                int count = 0;
                foreach (object scene in scenes)
                {
                    foreach (object wgo in Items(Read(scene, "wgoDataList")))
                    {
                        if (wgo == null) continue;
                        object building = buildingField.GetValue(wgo);
                        if (building == null || seen.Contains(building)) continue;
                        string id = Str(building, "TownBuildingId");
                        if (id.Length == 0 || !System.Object.Equals(Read(building, "IsActive"), true)) continue;
                        int tier = Convert.ToInt32(Read(building, "TierIndex"));
                        if (tier <= 0) continue;
                        object def = Read(building, "TownBuildingDef");
                        if (def == null || Str(def, "vendorId").Length == 0) continue;
                        if (!String.Equals(Str(def, "townBuildingType"), "Vendor", StringComparison.Ordinal)) continue;
                        object pos = Read(wgo, "Position");
                        if (!(pos is Vector3)) continue;
                        Vector2 point;
                        if (!Project((Vector3)pos, a, b, min.rotation.x, mapRect.sizeDelta, out point)) continue;
                        string label = Localize(id);
                        string vendor = Str(def, "vendorId"), icon = Str(def, "iconId"), character = Str(def, "characterId");
                        string kind = ChooseKind(id, vendor, icon, character, label);
                        Sprite sprite = Pixel(kind);
                        string diagnostic = "id=" + id + " | vendor=" + vendor + " | icon=" + icon + " | character=" + character + " | label=" + label + " | symbol=" + kind;
                        if (reportedShops.Add(diagnostic)) Logger.LogInfo("City Shop Markers: sklep " + diagnostic);
                        AddMarker(point, sprite, label + "  |  Poziom " + tier);
                        seen.Add(building);
                        count++;
                    }
                }
                dirty = false;
                Logger.LogInfo("City Shop Markers: znaczniki na mapie = " + count);
            }
            catch (Exception ex)
            {
                Clear();
                // Do not repeatedly log the same exception every frame.
                activeMap = map;
                dirty = false;
                retryAt = Time.unscaledTime + 30f;
                Logger.LogWarning("City Shop Markers: nie udalo sie odswiezyc mapy: " + ex);
            }
        }

        // Mirrors the game's UpdatePlayerPos X/Z projection, including its Y adjustment.
        internal static bool Project(Vector3 p, Vector3 a, Vector3 b, float rotationX, Vector2 size, out Vector2 point)
        {
            point = Vector2.zero;
            float z = p.z + p.y * Mathf.Tan(Mathf.Deg2Rad * rotationX);
            if (float.IsNaN(p.x) || float.IsNaN(z) || float.IsInfinity(p.x) || float.IsInfinity(z)) return false;
            if (!new Rect(Mathf.Min(a.x,b.x), Mathf.Min(a.z,b.z), Mathf.Abs(a.x-b.x), Mathf.Abs(a.z-b.z)).Contains(new Vector2(p.x,z))) return false;
            point = new Vector2((Mathf.InverseLerp(a.x,b.x,p.x)-0.5f)*size.x, (Mathf.InverseLerp(a.z,b.z,z)-0.5f)*size.y);
            return true;
        }

        private string Localize(string id)
        {
            try
            {
                if (localize != null)
                {
                    string value = localize.Invoke(null, new object[] { id }) as string;
                    if (!String.IsNullOrEmpty(value)) return value;
                }
            }
            catch { }
            return id;
        }

        private static bool Has(string key, params string[] parts)
        {
            foreach (string part in parts) if (key.Contains(part)) return true;
            return false;
        }

        // 16x16, individually authored pixel art. Transparent outside the
        // silhouette; one-pixel outline and shaded colors, never a square tile.
        private static readonly Dictionary<string, string> IconPatterns = new Dictionary<string, string>
        {
            { "fish", "............./.........B.C./....CCC.BBCC./..CCCCCBBBBB./.CWKCCCCBBBB./WCCBCCCCBBB../.CCBBBBBBBBC./..BBBBBB.BBC./....BBB...B../......B......" },
            { "medicine", "...YYYY.../...yyyy.../....SS..../....WW..../...WCCW.../..WCCCCW../..WWWWWW../..WWRRWW../..WRRRRW../..WWRRWW../..WWWWWW../...SSSS..." },
            { "potion", "....YY..../....yy..../....CC..../....CB..../...WCCB.../..WCCCCB../.WCPPPPBB./.WPPPPPpB./.BPPPPppB./..BppppB../...BBBB..." },
            { "bread", "......YYY..../...YYYYYYy.../.YWWYYoYYYYy./YWWYoYYYYYYYy/YWYoYYoYYyYyy/YYoYYoYYYYyyy/.YYYYYYyyyyo./..yyyyyyyy..." },
            { "beer", "...WWW.WW../..WWWWWWWW./.WWWWWWWWW./.YYYYYYYYYY/.YWWYYyYyYY/.YWYYYyYy.Y/.YYYYYyYyYY/.YYYYYyYYYY/.yyyyyyy.../..yyyyy...." },
            { "anvil", "......SS...../.....SWSS..../....SWSSSy.../....SSSyYYy../.....sYYyYY../......yYYy.../........y..../SSSSSSSSS..../.SSSSSSSSSSS./...sSSSSSs.../.....SSS...../...sSSSSSs.../..SSSSSSSS..." },
            { "shirt", "...WW..WW.../..WWWSSWWW../.WCCWWWWCCW./WCCCWCCWCCCW/WCCCWCCWCCCW/.SS.WCCW.SS./....WCCW..../....WCCW..../....WCCW..../....SSSS...." },
            { "gem", "...WCCCCC.../..WCCCCCCB../.WCCCBBCCCB./WCCWCCCBCCCB/.CCCBCBCCC.B/..CCCBCBCC../...CCBCCB.../....CBB.B..../.....BB....." },
            { "ring", ".....P...../....WPP..../...WPPpP.../...PPppP.../....ppp..../....YYY..../..YYyyyYY../.YY.....YY./.Yy.....yY./.Yy.....yY./..YYyyyYY../...YYYYY..." },
            { "chair", "..YYYYYY../..YNNNNY../..YNNNNY../..YYYYYY../..Y....Y../..Y....Y../.YYYYYYYY./.YNNNNNNY./.yyyyyyyy./..y....y../..y....y../..y....y.." },
            { "carrot", "..........gg./.........gGG./.......GGgG../.......GgG.../.....OOGG..../....OYOoG..../...OYYOo...../..OYOoo....../.OYOo......../OYOo........./Ooo........../oo..........." },
            { "meat", ".....WW...../...WWSSS..../..WRRRRRS.../.WRFRRRRRS../WRFRRRRRrRS./WRRRRRRRrrS./.RRRRRrrrS../..rrrrrS..../...SSSS...../.....SSW..../......WW...." },
            { "book", "..rrrrrrrr./.rWWWWWWW.r/.rWNNWNNWr./.rWNWWNNWr./.rWWWWWWWr./.rWNNWNNWr./.rWWWWWWWr./.rWWWWWWWr./.rNNNNNNNr./..rrrrrrrr." },
            { "wood", "..NNN..NNN../.NDDNN.NDDN./.NDNNN.NDNN./..NNN...NNN./..nnnYYYYnn./.nnNNNNNNNn./nnNNYYYYNNn./NNNNNNNNNnn./.nnnNNNNnn../..nnnnnnn..." },
            { "stone", "......SS...../....SSWSS..../...SWSSSSs.../..SSSSSSSss../.SSSSSSSsss../.SWSSSSssss../..ssssssss.../....ssss....." },
            { "market", "...YYYYYY.../..YRWRWRWY../.YRWRWRWRWY./YRWRWRWRWRWY/.RWRWRWRWRW./..NN....NN../..NYYYYYYN../..NYYGGYYN../..NYYYYYYN../..NNNNNNNN.." },
            { "flower", ".....PP...../...PPWWPP.../..PWWYWWP.../..PWYYYWPP../...PPWPP..../....PPG...../......Gg..../..GGG.Gg..../...GGGGgGG../....GGGgG.../......gg...." },
            { "bag", "....YYYY..../....Yyy...../...YYYYYY.../..YNNNNNNY../.YNNYYNNNNY./.YNYYYYYNNY./.YNYYNNNNNY./.YNNYYNNNNY./.YNNNNNNNyY./..yyyyyyyy.." },
            { "bricks", "....ORRRRo../....ORRRro../....orrrro../..ORRRR.ORRo/..ORRRr.ORro/..orrrr.orrro/ORRR.ORRRRo./ORRr.ORRRro./orrr.orrrro." },
            { "barrel", "...NNNNNN.../..NYNNNNnN../.SSSSSSSSSs./.NYNYNNNnDn./NYNYNNNnDnDn/NYNYNNNnDnDn/SSSSSSSSSSss/NYNYNNNnDnDn/NYNYNNNnDnDn/.NYNYNNnDn../.SSSSSSSSs../..nnnnnnnn.." },
            { "scroll", "..NNNNNNNN../.NWWWWWWWWN./.NWWDDDDWWN./..WWWWWWWW../..WWDDDDWW../..WWWWWWWW../..WWDDDDWW../..WWWWWWWW../.NWWWWWWWWN./..NNNNNNNN.." },
        };

        // Exact identities confirmed by the player's 0.1.2 diagnostic log.
        // Tier suffixes (_t1, _t2, ...) do not change the type of the shop.
        private static readonly Dictionary<string, string> KnownBuildingKinds =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Pharmacy", "medicine" },
            { "Vegetable", "carrot" },
            { "Builder", "bricks" },
            { "Shalman", "beer" },
            { "Blacksmith", "anvil" },
            { "Brewery", "barrel" },
            { "Fish", "fish" },
            { "Furniture", "chair" },
            { "Tailor", "shirt" },
            { "Bakery", "bread" },
            { "Jeweler", "ring" },
        };

        private static readonly Dictionary<string, string> KnownVendorKinds =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "t_b_apothecary", "medicine" },
            { "t_b_vegetabler", "carrot" },
            { "t_b_builder", "bricks" },
            { "t_b_shalman", "beer" },
            { "t_b_blacksmith", "anvil" },
            { "t_b_brewer", "barrel" },
            { "t_b_fisher", "fish" },
            { "t_b_furniturer", "chair" },
            { "t_b_tailor", "shirt" },
            { "t_b_baker", "bread" },
            { "t_b_jeweler", "ring" },
        };

        private static string BuildingBaseId(string id)
        {
            int suffix = id.LastIndexOf("_t", StringComparison.OrdinalIgnoreCase);
            if (suffix <= 0 || suffix + 2 == id.Length) return id;
            for (int i = suffix + 2; i < id.Length; i++)
                if (id[i] < '0' || id[i] > '9') return id;
            return id.Substring(0, suffix);
        }

        private static string Fold(string value)
        {
            string normalized = (value ?? "").ToLowerInvariant().Replace('ł','l').Normalize(System.Text.NormalizationForm.FormD);
            var result = new System.Text.StringBuilder(normalized.Length);
            foreach (char c in normalized)
            {
                if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark) continue;
                result.Append(c == '_' || c == '-' ? ' ' : c);
            }
            return result.ToString();
        }

        private string ChooseKind(string id, string vendor, string icon, string character, string label)
        {
            // Optional exact building/vendor id overrides for data-only shops.
            foreach (string entry in iconOverrides.Value.Split(';'))
            {
                string[] pair = entry.Split(new char[] { '=' }, 2);
                if (pair.Length != 2) continue;
                string exact = pair[0].Trim();
                string kind = pair[1].Trim().ToLowerInvariant();
                if (exact.Length > 0 && IconPatterns.ContainsKey(kind) &&
                    (String.Equals(exact,id,StringComparison.OrdinalIgnoreCase) || String.Equals(exact,vendor,StringComparison.OrdinalIgnoreCase)))
                    return kind;
            }
            string known;
            if (KnownBuildingKinds.TryGetValue(BuildingBaseId(id), out known)) return known;
            if (KnownVendorKinds.TryGetValue(vendor, out known)) return known;
            // Fallback for newly introduced or not yet observed shops.
            string kindFromId = MatchKind(Fold(id + " " + vendor));
            if (kindFromId != null) return kindFromId;
            string kindFromIcon = MatchKind(Fold(icon));
            if (kindFromIcon != null) return kindFromIcon;
            string kindFromLabel = MatchKind(Fold(label + " " + character));
            return kindFromLabel ?? "market";
        }

        private static string MatchKind(string key)
        {
            if (Has(key,"fish","ryb","fisher")) return "fish";
            if (Has(key,"apothec","apte","pharma","medicine","medic","chemist","healer","doctor","lekar","zielarz")) return "medicine";
            if (Has(key,"alchem","potion","elixir","mikstur")) return "potion";
            if (Has(key,"jewel","jubiler","goldsmith","gold smith","silversmith","goldsmith","pierścion","pierscion","ring shop")) return "ring";
            if (Has(key,"gem","diamond","crystal","klejnot","diament")) return "gem";
            if (Has(key,"bread","bakery","baker","piek","chleb","pastry")) return "bread";
            if (Has(key,"brewery","brewer","browar")) return "barrel";
            if (Has(key,"builder","construction","budownicz","budowlan")) return "bricks";
            if (Has(key,"tavern","innkeeper","shalman","beer","wine","pub","karcz","tawern","piwo","alcohol","winia")) return "beer";
            if (Has(key,"smith","forge","anvil","kowal","metalwork","armorer","armourer","weapon")) return "anvil";
            if (Has(key,"tailor","cloth","textile","weaver","seamstress","kraw","tkacz","tkanin","garment","odziez","leather","tanner","garbar")) return "shirt";
            if (Has(key,"furnitur","chair","carpenter","joiner","woodcarver","mebl","stolar","ciesla")) return "chair";
            if (Has(key,"vegetab","grocer","fruit","garden","carrot","warzy","owoc","ogrod","farmer")) return "carrot";
            if (Has(key,"butcher","meat","rzezn","mies","wedlin")) return "meat";
            if (Has(key,"book","paper","library","scribe","ksieg","papier","bibliot","skryb")) return "book";
            if (Has(key,"wood","lumber","timber","sawmill","plank","drew","tartak","deski")) return "wood";
            if (Has(key,"stone","mason","brick","quarry","kamien","cegl","murars")) return "stone";
            if (Has(key,"florist","flower","kwiat")) return "flower";
            if (Has(key,"bag","sack","torb","plecak")) return "bag";
            if (Has(key,"scroll","parchment","zw oj","zwoj","pergamin")) return "scroll";
            return null;
        }

        private static Color32 Palette(char code)
        {
            uint rgb;
            switch (code)
            {
                case 'W': rgb=0xFFF2D3; break;
                case 'w': rgb=0xD6CEBD; break;
                case 'C': rgb=0x83DDF1; break;
                case 'B': rgb=0x3299D0; break;
                case 'b': rgb=0x255B94; break;
                case 'G': rgb=0x8DCF48; break;
                case 'g': rgb=0x467A2B; break;
                case 'Y': rgb=0xFFD05E; break;
                case 'y': rgb=0xA86B26; break;
                case 'O': rgb=0xF99B3D; break;
                case 'o': rgb=0xBF5B27; break;
                case 'R': rgb=0xE94A47; break;
                case 'r': rgb=0x99373C; break;
                case 'P': rgb=0xCF79F0; break;
                case 'p': rgb=0x813C9D; break;
                case 'S': rgb=0xB9CDD7; break;
                case 's': rgb=0x647783; break;
                case 'N': rgb=0xDAAB67; break;
                case 'n': rgb=0x9E6338; break;
                case 'D': rgb=0x704628; break;
                case 'K': rgb=0x251D1C; break;
                case 'F': rgb=0xF89E9A; break;
                default: return new Color32(0,0,0,0);
            }
            return new Color32((byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb,255);
        }

        private Sprite Pixel(string kind)
        {
            Sprite sprite;
            if (generated.TryGetValue(kind,out sprite)) return sprite;
            string[] rows = IconPatterns[kind].Split('/');
            const int size=16;
            int width=0;
            foreach(string row in rows) width=Math.Max(width,row.Length);
            int x0=(size-width)/2, y0=(size-rows.Length)/2;
            var fill = new Color32[size*size];
            var pixels = new Color32[size*size];
            for(int y=0;y<rows.Length;y++)
                for(int x=0;x<rows[y].Length;x++)
                    fill[(size-1-y-y0)*size+x+x0]=Palette(rows[y][x]);
            // Outline only touches the colored silhouette. All other pixels
            // remain alpha zero, including the corners of the sprite.
            for(int y=0;y<size;y++)
                for(int x=0;x<size;x++)
                {
                    if(fill[y*size+x].a!=0)
                    {
                        pixels[y*size+x]=fill[y*size+x];
                        continue;
                    }
                    bool edge=false;
                    for(int dy=-1;dy<=1;dy++)
                        for(int dx=-1;dx<=1;dx++)
                        {
                            int xx=x+dx, yy=y+dy;
                            if(xx>=0 && xx<size && yy>=0 && yy<size && fill[yy*size+xx].a!=0)
                                edge=true;
                        }
                    if(edge) pixels[y*size+x]=new Color32(49,33,28,255);
                }
            var tex = new Texture2D(size,size,TextureFormat.RGBA32,false);
            tex.filterMode=FilterMode.Point;
            tex.wrapMode=TextureWrapMode.Clamp;
            tex.SetPixels32(pixels);
            tex.Apply(false,true);
            sprite=Sprite.Create(tex,new Rect(0,0,size,size),new Vector2(0.5f,0.5f),100f);
            generated.Add(kind,sprite);
            textures.Add(tex);
            return sprite;
        }

        private static RectTransform NewRect(string name, Transform parent, Vector2 pos, Vector2 size)
        {
            var obj = new GameObject(name, typeof(RectTransform));
            var rect = (RectTransform)obj.transform;
            rect.SetParent(parent,false);
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f,0.5f);
            rect.anchoredPosition = pos;
            rect.sizeDelta = size;
            rect.localScale = Vector3.one;
            return rect;
        }

        private void AddMarker(Vector2 point, Sprite sprite, string label)
        {
            float s = markerSize.Value;
            RectTransform rect = NewRect("Shop: " + label, root, point, new Vector2(s,s));
            var image = rect.gameObject.AddComponent<Image>();
            image.color = Color.white;
            image.sprite = sprite;
            image.preserveAspect = true;
            image.raycastTarget = false;
            markers.Add(new Marker { Rect = rect, Label = label });
        }

        private void OnGUI()
        {
            if (!tooltipConfig.Value || !enabledConfig.Value || root == null || viewport == null || !root.gameObject.activeInHierarchy || Event.current == null || Event.current.type != EventType.Repaint) return;
            var canvas = root.GetComponentInParent<Canvas>();
            if (canvas == null) return;
            Camera cam = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            Vector2 mouse = Event.current.mousePosition;
            Vector2 screen = new Vector2(mouse.x, Screen.height-mouse.y);
            if (!RectTransformUtility.RectangleContainsScreenPoint(viewport,screen,cam)) return;
            for (int i=markers.Count-1;i>=0;i--)
            {
                Marker m = markers[i];
                if (m.Rect == null || !RectTransformUtility.RectangleContainsScreenPoint(m.Rect,screen,cam)) continue;
                float width = Mathf.Min(Screen.width, Mathf.Max(120f,GUI.skin.box.CalcSize(new GUIContent(m.Label)).x+20f));
                GUI.Box(new Rect(Mathf.Clamp(mouse.x+12f,0f,Screen.width-width), Mathf.Clamp(mouse.y+18f,0f,Mathf.Max(0f,Screen.height-30f)), width,30f),m.Label);
                break;
            }
        }

        private void Clear()
        {
            if (root != null) { root.gameObject.SetActive(false); Destroy(root.gameObject); }
            root = null; viewport = null; activeMap = null; markers.Clear(); dirty = true;
        }
        private void OnDestroy()
        {
            if (instance != this) return;
            instance = null;
            if (harmony != null) harmony.UnpatchSelf();
            Clear();
            foreach (Sprite s in generated.Values) if (s != null) Destroy(s);
            foreach (Texture2D t in textures) if (t != null) Destroy(t);
        }
    }
}
