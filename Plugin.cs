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
        public const string Version = "0.1.0";
        private const string GameHash = "7f8170ceee77ca3750aae1532a989f696742ecccb16491090dffb3f52099dfa4";
        private static Plugin instance;
        private Harmony harmony;
        private ConfigEntry<bool> enabledConfig;
        private ConfigEntry<float> markerSize;
        private ConfigEntry<bool> tooltipConfig;
        private Component activeMap;
        private RectTransform root, viewport;
        private readonly List<Marker> markers = new List<Marker>();
        private readonly Dictionary<string, Sprite> generated = new Dictionary<string, Sprite>();
        private readonly List<Texture2D> textures = new List<Texture2D>();
        private bool dirty = true;
        private float retryAt;
        private Type mainType, guiType, spritesType, localeType;
        private FieldInfo buildingField;
        private MethodInfo getSprite, localize;

        private sealed class Marker
        {
            public RectTransform Rect;
            public string Label;
        }

        private void Awake()
        {
            enabledConfig = Config.Bind("Ogolne", "Wlaczony", true, "Pokazuj odbudowane sklepy na mapie.");
            markerSize = Config.Bind("Mapa", "Rozmiar", 28f, new ConfigDescription("Rozmiar ikony w jednostkach mapy.", new AcceptableValueRange<float>(12f, 64f)));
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
                spritesType = AccessTools.TypeByName("LazyBearTechnology.EasySpritesCollection");
                localeType = AccessTools.TypeByName("LazyBearTechnology.LLBase");
                if (spritesType != null) getSprite = AccessTools.Method(spritesType, "GetSprite", new Type[] { typeof(string), typeof(string) });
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
                if (harmony != null) harmony.UnpatchAll(Guid);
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

        private static object Read(object target, string name)
        {
            if (target == null) return null;
            Type t = target as Type;
            object receiver = null;
            if (t == null) { t = target.GetType(); receiver = target; }
            PropertyInfo p = AccessTools.Property(t, name);
            if (p != null) return p.GetValue(receiver, null);
            FieldInfo f = AccessTools.Field(t, name);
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
                        string key = (id + " " + Str(def, "vendorId") + " " + Str(def, "iconId") + " " + Str(def, "characterId") + " " + label).ToLowerInvariant();
                        Sprite sprite = ChooseSprite(key, Str(def, "iconId"));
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

        private Sprite ChooseSprite(string key, string icon)
        {
            if (Has(key, "fish", "ryb", "fisher")) return Pixel("fish", new string[] {
                "............", "...........#", "....####..##", "..##########",
                ".##.########", "############", ".###########", "..##########",
                "....####..##", "...........#", "............", "............"
            }, new Color32(112,201,235,255));
            if (Has(key, "apothec", "apte", "pharma", "medicine", "medic", "chemist", "healer", "alchem", "potion"))
                return Pixel("medicine", new string[] {
                "....####....", "....####....", ".....##.....", "....####....",
                "...######...", "..########..", "..###..###..", "..##....##..",
                "..###..###..", "..########..", "...######...", "............"
            }, new Color32(233,110,142,255));
            // Use the same distinct building sprite as the original construction UI.
            try
            {
                if (getSprite != null && !String.IsNullOrEmpty(icon))
                {
                    object collection = Read(spritesType, "Instance");
                    if (collection != null)
                    {
                        var sprite = getSprite.Invoke(collection, new object[] { icon, "i_b_goc_tent" }) as Sprite;
                        if (sprite != null) return sprite;
                    }
                }
            }
            catch { }
            return Pixel("shop", new string[] {
                "............", "..########..", ".##########.", "############",
                ".##.##.##.#.", ".##########.", "..##....##..", "..##.##.##..",
                "..##.##.##..", "..########..", "............", "............"
            }, new Color32(255,199,108,255));
        }

        private Sprite Pixel(string key, string[] pattern, Color32 color)
        {
            Sprite sprite;
            if (generated.TryGetValue(key, out sprite)) return sprite;
            int w = pattern[0].Length, h = pattern.Length;
            var tex = new Texture2D(w,h,TextureFormat.RGBA32,false);
            tex.filterMode = FilterMode.Point;
            tex.wrapMode = TextureWrapMode.Clamp;
            var pixels = new Color32[w*h];
            for (int y=0;y<h;y++)
                for(int x=0;x<w;x++)
                    if(pattern[h-y-1][x]=='#') pixels[y*w+x]=color;
            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            sprite = Sprite.Create(tex,new Rect(0,0,w,h),new Vector2(0.5f,0.5f),100f);
            generated.Add(key,sprite);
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
            var back = rect.gameObject.AddComponent<Image>();
            back.color = new Color(0.13f,0.09f,0.07f,0.88f);
            back.raycastTarget = false;
            RectTransform art = NewRect("Icon",rect,Vector2.zero,new Vector2(s-4f,s-4f));
            var image = art.gameObject.AddComponent<Image>();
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
            if (harmony != null) harmony.UnpatchAll(Guid);
            Clear();
            foreach (Sprite s in generated.Values) if (s != null) Destroy(s);
            foreach (Texture2D t in textures) if (t != null) Destroy(t);
        }
    }
}
