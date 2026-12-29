using System;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using MelonLoader;
using UnhollowerBaseLib;
using UnityEngine;
using UnityEngine.UI;

[assembly: MelonInfo(typeof(LIFix.LoadingMain), "LoadingImageFix", "1.6.0", "local")]

namespace LIFix
{
    /// <summary>
    /// 过场 loading 图片替换：直接把图片丢进 ModExportData\loading，不需要 asset.yml。
    /// </summary>
    public class LoadingMain : MelonMod
    {
        private static readonly string GameDir = ResolveGameDir();

        // 图片目录名不区分大小写：每次扫描时去 ModExportData 里找名字等于 LoadingImage 的文件夹（忽略大小写），
        // 所以 loadingimage / LOADINGIMAGE 之类都能认，文件夹改名/换位置也不用改代码。
        private const string ImgFolderName = "LoadingImage";

        private static string ResolveImgRoot()
        {
            var baseDir = Path.Combine(GameDir, "ModExportData");
            try
            {
                if (Directory.Exists(baseDir))
                {
                    foreach (var d in Directory.GetDirectories(baseDir))
                    {
                        if (string.Equals(Path.GetFileName(d), ImgFolderName, StringComparison.OrdinalIgnoreCase))
                            return d;
                    }
                }
            }
            catch { }
            return Path.Combine(baseDir, ImgFolderName);
        }

        private static int imgIdx = 0;
        private static int lastUiId = 0;
        private static float lastApplyTime = -99f;
        private static readonly Dictionary<string, Sprite> cache = new Dictionary<string, Sprite>();
        private static readonly Dictionary<string, long> cacheStamp = new Dictionary<string, long>();

        public override void OnApplicationStart()
        {
            try { new HarmonyLib.Harmony("lif.loading").PatchAll(); }
            catch (Exception e) { MelonLogger.Msg("[LIF] patch failed: " + e.Message); }

            MelonLogger.Msg("[LIF] ready v1.5  root=" + ResolveImgRoot());
            Scan();
        }

        // ---------- 游戏目录 ----------

        private static string ResolveGameDir()
        {
            var cands = new List<string>();
            try
            {
                var exe = System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName;
                if (!string.IsNullOrEmpty(exe)) cands.Add(Path.GetDirectoryName(exe));
            }
            catch { }
            try
            {
                var bd = AppDomain.CurrentDomain.BaseDirectory;
                if (!string.IsNullOrEmpty(bd)) cands.Add(bd.TrimEnd('\\', '/'));
            }
            catch { }
            try
            {
                var loc = typeof(LoadingMain).Assembly.Location;
                if (!string.IsNullOrEmpty(loc))
                {
                    var d = Path.GetDirectoryName(loc);
                    if (d != null && string.Equals(Path.GetFileName(d), "Mods", StringComparison.OrdinalIgnoreCase))
                        cands.Add(Path.GetDirectoryName(d));
                }
            }
            catch { }

            foreach (var c in cands)
            {
                if (string.IsNullOrEmpty(c)) continue;
                if (Directory.Exists(Path.Combine(c, "ModExportData"))) return c;
                if (File.Exists(Path.Combine(c, "guigubahuang.exe"))) return c;
            }
            return cands.Count > 0 && !string.IsNullOrEmpty(cands[0]) ? cands[0] : AppDomain.CurrentDomain.BaseDirectory;
        }

        // ---------- 图片扫描 / 轮播 ----------

        private static List<string> Scan()
        {
            var found = new List<string>();
            try
            {
                string root = ResolveImgRoot();
                if (!Directory.Exists(root))
                {
                    MelonLogger.Msg("[LIF] folder not found: " + root);
                    return found;
                }
                foreach (var f in Directory.GetFiles(root))
                {
                    string ext = Path.GetExtension(f).ToLowerInvariant();
                    if (ext != ".png" && ext != ".jpg" && ext != ".jpeg") continue;
                    found.Add(f);
                }
                found.Sort(NaturalCompare);
                foreach (var f in found) MelonLogger.Msg("[LIF] found image: " + Path.GetFileName(f));
                MelonLogger.Msg("[LIF] images loaded = " + found.Count);
            }
            catch (Exception e) { MelonLogger.Msg("[LIF] scan error: " + e.Message); }
            return found;
        }

        private static int NaturalCompare(string a, string b)
        {
            string na = Path.GetFileName(a).ToLowerInvariant();
            string nb = Path.GetFileName(b).ToLowerInvariant();
            int i = 0, j = 0;
            while (i < na.Length && j < nb.Length)
            {
                if (char.IsDigit(na[i]) && char.IsDigit(nb[j]))
                {
                    int si = i, sj = j;
                    while (i < na.Length && char.IsDigit(na[i])) i++;
                    while (j < nb.Length && char.IsDigit(nb[j])) j++;
                    string da = na.Substring(si, i - si).TrimStart('0');
                    string db = nb.Substring(sj, j - sj).TrimStart('0');
                    if (da.Length != db.Length) return da.Length - db.Length;
                    int c0 = string.CompareOrdinal(da, db);
                    if (c0 != 0) return c0;
                }
                else
                {
                    int c = char.ToLowerInvariant(na[i]).CompareTo(char.ToLowerInvariant(nb[j]));
                    if (c != 0) return c;
                    i++; j++;
                }
            }
            return (na.Length - i) - (nb.Length - j);
        }

        /// <summary>取下一张并让轮播前进（只给正式过场用）。</summary>
        private static Sprite NextSprite()
        {
            var files = Scan();   // 每次进 loading 都重扫：增删改名不用重启
            if (files.Count == 0) return null;

            int idx = imgIdx % files.Count;
            imgIdx = (idx + 1) % files.Count;
            string path = files[idx];
            MelonLogger.Msg("[LIF] pick #" + (idx + 1) + "/" + files.Count + "  " + Path.GetFileName(path));
            return LoadSprite(path);
        }

        /// <summary>看当前这张，但不推进轮播（给同一轮加载里的辅助界面用）。</summary>
        private static Sprite PeekSprite()
        {
            var files = Scan();
            if (files.Count == 0) return null;

            int idx = imgIdx == 0 ? 0 : ((imgIdx - 1) % files.Count + files.Count) % files.Count;
            string path = files[idx];
            MelonLogger.Msg("[LIF] peek #" + (idx + 1) + "/" + files.Count + "  " + Path.GetFileName(path));
            return LoadSprite(path);
        }

        private static Sprite LoadSprite(string path)
        {
            try
            {
                long stamp = File.GetLastWriteTimeUtc(path).Ticks;
                Sprite cached;
                if (cache.TryGetValue(path, out cached) && cached != null
                    && cacheStamp.TryGetValue(path, out var old) && old == stamp)
                    return cached;

                byte[] data = File.ReadAllBytes(path);
                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!ImageConversion.LoadImage(tex, (Il2CppStructArray<byte>)data))
                {
                    MelonLogger.Msg("[LIF] decode failed: " + path);
                    return null;
                }
                tex.wrapMode = TextureWrapMode.Clamp;
                tex.filterMode = FilterMode.Bilinear;

                var spr = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f), 100f);
                cache[path] = spr;
                cacheStamp[path] = stamp;
                MelonLogger.Msg("[LIF] sprite " + tex.width + "x" + tex.height + " <- " + Path.GetFileName(path));
                return spr;
            }
            catch (Exception e)
            {
                MelonLogger.Msg("[LIF] load error: " + e.Message);
                return null;
            }
        }

        // ---------- 套到 loading 界面上 ----------

        /// <summary>把图片贴到 loading 大图界面自带的背景 Image 上，并顶掉别人（比如 Fatury）在同位置加的整屏图。</summary>
        public static void Apply(Image gameBg, Transform root, string tag, bool advance)
        {
            try
            {
                if (root == null) return;

                // 同一个 loading 界面每次弹出时 Init 会被调用两次（游戏内部先初始化再补一次），
                // 两次都换图就会连续跳两张、最后停在第二张上，看起来像“永远只显示某一个文件”。
                // 实例级去重：同一个界面对象只处理一次。
                int id = root.GetInstanceID();
                if (id == lastUiId && (Time.realtimeSinceStartup - lastApplyTime) < 2f)
                {
                    MelonLogger.Msg("[LIF] " + tag + ": same ui, keep current image (skip)");
                    return;
                }
                lastUiId = id;
                lastApplyTime = Time.realtimeSinceStartup;

                // 只有正式过场（UILoadingBig）才推进轮播；启动时的缓存修复界面、开局加载界面都只是
                // 跟着显示同一张，否则一次加载流程会连跳两张图。
                Sprite spr = advance ? NextSprite() : PeekSprite();
                if (spr == null) { MelonLogger.Msg("[LIF] " + tag + ": nothing to apply"); return; }

                // 回到 v1.6 的做法：只动游戏自己那一个背景 Image（就是界面传进来的 imgBG），
                // 别去扫一堆铺满屏幕的 Image——那些是画面分割用的条带，全塞同一张图就会拼成一条条的。
                Transform host = FindRootCanvas(root);
                Image bg = PickArtImage(gameBg, root);
                if (bg == null) { MelonLogger.Msg("[LIF] " + tag + ": no bg image found"); return; }

                var hostRt = host as RectTransform;
                Vector2 area = (hostRt != null && hostRt.rect.width > 1f && hostRt.rect.height > 1f)
                    ? hostRt.rect.size
                    : new Vector2(Screen.width, Screen.height);
                float aspect = area.x / Mathf.Max(1f, area.y);

                Sprite fitted = FitSprite(spr, aspect);   // 按屏幕比例裁成 16:9，Image 再拉伸也不变形
                if (fitted == null) fitted = spr;

                ForceFullScreen(bg, root, tag);
                ApplyToImage(bg, fitted, tag);
                MelonLogger.Msg("[LIF] " + tag + ": set bg " + bg.gameObject.name + ", tex="
                    + fitted.texture.width + "x" + fitted.texture.height + " area=" + Fmt(area)
                    + " aspect=" + aspect.ToString("F3"));

                // 游戏在 loading 期间会反复刷新这层背景（有时是延迟加载完再显示），
                // 所以记下这个界面和这张图，接下来一段时间持续再塞一遍。
                curSprite = fitted;
                curTargets = new List<Image>();
                curTargets.Add(bg);
                activeRoot = host;
                activeUntil = Time.realtimeSinceStartup + 30f;
                ReassertCover();
            }
            catch (Exception e) { MelonLogger.Msg("[LIF] apply error: " + e); }
        }

        private static Transform activeRoot;
        private static float activeUntil = -1f;
        private static int reassertFrame = 0;

        /// <summary>往上找到最外层的 Canvas 节点（loading 界面只是它下面的一个子节点）。</summary>
        private static Transform FindRootCanvas(Transform t)
        {
            try
            {
                Transform cur = t, top = t;
                int guard = 0;
                while (cur != null && guard++ < 32)
                {
                    if (cur.GetComponent<Canvas>() != null) top = cur;
                    cur = cur.parent;
                }
                return top != null ? top : t;
            }
            catch (Exception) { return t; }
        }

        /// <summary>把 loading 期间的 UI 结构打一份到日志，方便出问题时定位是谁挡住了。</summary>
        private static void DumpTree(Transform host, string tag)
        {
            try
            {
                if (host == null) return;
                MelonLogger.Msg("[LIF] " + tag + ": ui tree of " + host.name);
                int n = 0;
                DumpNode(host, 0, ref n, tag);
            }
            catch (Exception) { }
        }

        private static void DumpNode(Transform t, int depth, ref int n, string tag)
        {
            if (t == null || n >= 40 || depth > 3) return;
            try
            {
                var parts = new List<string>();
                foreach (var c in t.GetComponents<Component>())
                {
                    if (c == null) continue;
                    var name = c.GetType().Name;
                    if (name == "RectTransform" || name == "Transform") continue;
                    if (c is Image im) name += "(sprite=" + (im.sprite != null ? im.sprite.name : "null") + ",en=" + im.enabled + ")";
                    if (c is RawImage ri) name += "(tex=" + (ri.texture != null ? ri.texture.name : "null") + ",en=" + ri.enabled + ")";
                    if (c is Canvas cv) name += "(order=" + cv.sortingOrder + ")";
                    parts.Add(name);
                }
                var rt = t as RectTransform;
                MelonLogger.Msg("[LIF]   " + new string(' ', depth * 2) + t.name
                    + (rt != null ? " [" + Fmt(rt.rect.size) + "]" : "")
                    + " {" + string.Join(",", parts.ToArray()) + "}");
                n++;
                for (int i = 0; i < t.childCount; i++) DumpNode(t.GetChild(i), depth + 1, ref n, tag);
            }
            catch (Exception) { }
        }

        private static Sprite curSprite;
        private static List<Image> curTargets;

        /// <summary>每帧把我们的图重新塞回游戏那层背景，防止游戏自己刷新把它顶掉。</summary>
        private static void ReassertCover()
        {
            try
            {
                if (activeRoot == null || curSprite == null || curTargets == null) return;
                if (Time.realtimeSinceStartup > activeUntil) { activeRoot = null; curTargets = null; return; }
                if (!activeRoot.gameObject.activeInHierarchy) { activeRoot = null; curTargets = null; return; }

                reassertFrame++;
                if (reassertFrame % 20 != 0) return;   // 20 帧一次足够，别每帧写一遍
                foreach (var img in curTargets)
                {
                    if (img == null) continue;
                    ApplyToImage(img, curSprite, "reassert");
                }
            }
            catch (Exception e) { MelonLogger.Msg("[LIF] reassert error: " + e.Message); }
        }

        /// <summary>选一个背景 Image：优先用界面传进来的 imgBG，没有再在 loading 界面里找贴图为 loadingBG 的那个。</summary>
        private static Image PickArtImage(Image gameBg, Transform root)
        {
            try
            {
                if (gameBg != null) return gameBg;
                if (root == null) return null;
                foreach (var img in root.GetComponentsInChildren<Image>(true))
                {
                    if (img == null) continue;
                    string n = img.sprite != null ? (img.sprite.name ?? "") : "";
                    if (n.IndexOf("jindu", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    if (n.IndexOf("loadingBG", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        MelonLogger.Msg("[LIF] fallback bg: " + img.gameObject.name + " sprite=" + n);
                        return img;
                    }
                }
            }
            catch (Exception e) { MelonLogger.Msg("[LIF] pick bg error: " + e.Message); }
            return null;
        }

        /// <summary>把图塞进这个 Image：简单模式、不保持比例（比例已在贴图上裁好）、不挡射线。</summary>
        private static void ApplyToImage(Image img, Sprite spr, string tag)
        {
            try
            {
                if (img == null || spr == null) return;
                if (!img.gameObject.activeSelf) img.gameObject.SetActive(true);
                img.enabled = true;
                img.type = Image.Type.Simple;
                img.preserveAspect = false;
                img.raycastTarget = false;
                img.color = Color.white;
                if (img.sprite != spr) img.sprite = spr;
                try { img.canvasRenderer.SetAlpha(1f); } catch (Exception) { }
            }
            catch (Exception e) { MelonLogger.Msg("[LIF] " + tag + " apply image error: " + e.Message); }
        }

        // ---------- 贴图按屏幕比例预裁（Image 只会拉伸，没法自己裁） ----------

        private static readonly Dictionary<string, Sprite> fitCache = new Dictionary<string, Sprite>();

        private static Sprite FitSprite(Sprite src, float aspect)
        {
            try
            {
                if (src == null || src.texture == null) return null;
                if (aspect <= 0.1f) return src;
                var tex = src.texture;
                int key2 = Mathf.RoundToInt(aspect * 1000f);
                string key = tex.GetInstanceID() + "@" + key2;
                Sprite cached;
                if (fitCache.TryGetValue(key, out cached) && cached != null && cached.texture != null) return cached;

                float srcAspect = (float)tex.width / (float)tex.height;
                if (Mathf.Abs(srcAspect - aspect) < 0.002f) { fitCache[key] = src; return src; }

                Sprite made = CropToAspect(tex, aspect);
                if (made == null) return src;
                fitCache[key] = made;
                MelonLogger.Msg("[LIF] crop " + tex.width + "x" + tex.height + " -> "
                    + made.texture.width + "x" + made.texture.height + " (aspect " + aspect.ToString("F3") + ")");
                return made;
            }
            catch (Exception e) { MelonLogger.Msg("[LIF] fit error: " + e.Message); return src; }
        }

        private static Sprite CropToAspect(Texture src, float aspect)
        {
            RenderTexture rt = null;
            RenderTexture prev = null;
            try
            {
                int h = 1080;
                int w = Mathf.Clamp(Mathf.RoundToInt(h * aspect), 16, 8192);

                float srcAspect = (float)src.width / (float)src.height;
                float sx = 1f, sy = 1f, ox = 0f, oy = 0f;
                if (srcAspect > aspect)
                {
                    sx = aspect / srcAspect;         // 裁掉左右
                    ox = (1f - sx) * 0.5f;
                }
                else
                {
                    sy = srcAspect / aspect;         // 裁掉上下
                    oy = (1f - sy) * 0.5f;
                }

                rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                Graphics.Blit(src, rt, new Vector2(sx, sy), new Vector2(ox, oy));

                var outTex = new Texture2D(w, h, TextureFormat.RGBA32, false);
                prev = RenderTexture.active;
                RenderTexture.active = rt;
                outTex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                outTex.Apply();
                RenderTexture.active = prev;
                prev = null;

                outTex.wrapMode = TextureWrapMode.Clamp;
                outTex.filterMode = FilterMode.Bilinear;
                return Sprite.Create(outTex, new Rect(0, 0, w, h), new Vector2(0.5f, 0.5f), 100f);
            }
            catch (Exception e) { MelonLogger.Msg("[LIF] crop error: " + e.Message); return null; }
            finally
            {
                try { if (prev != null) RenderTexture.active = null; } catch (Exception) { }
                try { if (rt != null) RenderTexture.ReleaseTemporary(rt); } catch (Exception) { }
            }
        }

        /// <summary>铺满显示（cover）：等比放大到刚好填满，多出来的裁掉。RawImage 用 uvRect 取中间那块，不拉伸。</summary>
        private static void FitCover(RawImage raw, Texture tex, Vector2 area)
        {
            try
            {
                if (raw == null || tex == null || tex.width <= 0 || tex.height <= 0) return;
                if (area.x <= 1f || area.y <= 1f) return;

                float areaAspect = area.x / area.y;
                float imgAspect = (float)tex.width / (float)tex.height;
                Rect uv;
                if (imgAspect > areaAspect)
                {
                    // 图比屏幕更宽：裁掉左右
                    float w = areaAspect / imgAspect;
                    uv = new Rect((1f - w) * 0.5f, 0f, w, 1f);
                }
                else
                {
                    // 图比屏幕更高：裁掉上下
                    float h = imgAspect / areaAspect;
                    uv = new Rect(0f, (1f - h) * 0.5f, 1f, h);
                }
                raw.uvRect = uv;
            }
            catch (Exception e) { MelonLogger.Msg("[LIF] fit cover error: " + e.Message); }
        }

        /// <summary>在 loading 界面根节点下找到（或创建）我们自己的整屏 RawImage。</summary>
        private static RawImage EnsureOverlay(Transform root, string tag)
        {
            try
            {
                if (root == null) return null;

                Transform found = root.Find("LIF_LoadingBg");
                GameObject go = found != null ? found.gameObject : null;
                if (go == null)
                {
                    go = new GameObject("LIF_LoadingBg");
                    go.AddComponent<RectTransform>();
                    go.transform.SetParent(root, false);
                    go.AddComponent<RawImage>();
                    MelonLogger.Msg("[LIF] " + tag + ": built cover overlay");
                }

                var rt = go.GetComponent<RectTransform>();
                rt.anchorMin = Vector2.zero;
                rt.anchorMax = Vector2.one;
                rt.offsetMin = Vector2.zero;
                rt.offsetMax = Vector2.zero;
                rt.pivot = new Vector2(0.5f, 0.5f);
                rt.anchoredPosition = Vector2.zero;
                rt.localScale = Vector3.one;
                rt.SetAsFirstSibling();      // 放在最底层，别盖住进度条和文字

                var raw = go.GetComponent<RawImage>();
                raw.raycastTarget = false;
                raw.enabled = true;
                if (!go.activeSelf) go.SetActive(true);
                return raw;
            }
            catch (Exception e)
            {
                MelonLogger.Msg("[LIF] ensure overlay error: " + e.Message);
                return null;
            }
        }

        /// <summary>把背景 Image 强行撑满整个 loading 界面（原图元素往往是个小尺寸的图）。</summary>
        private static void ForceFullScreen(Image img, Transform root, string tag)
        {
            try
            {
                var rt = img.rectTransform;
                var rootRt = root as RectTransform;
                LogRect(tag, "before", rt, rootRt);

                rt.anchorMin = Vector2.zero;
                rt.anchorMax = Vector2.one;
                rt.offsetMin = Vector2.zero;
                rt.offsetMax = Vector2.zero;
                rt.pivot = new Vector2(0.5f, 0.5f);
                rt.anchoredPosition = Vector2.zero;
                rt.localScale = Vector3.one;

                // 撑到父级后如果还是明显小于整屏（父级本身就小），就把它挂到 loading 根下铺满
                if (rootRt != null)
                {
                    var rs = rootRt.rect.size;
                    var s = rt.rect.size;
                    if (rs.x > 1f && rs.y > 1f && (s.x < rs.x * 0.9f || s.y < rs.y * 0.9f))
                    {
                        MelonLogger.Msg("[LIF] " + tag + ": parent too small (" + Fmt(s) + " vs " + Fmt(rs) + "), reparent to root");
                        rt.SetParent(root, false);
                        rt.anchorMin = Vector2.zero;
                        rt.anchorMax = Vector2.one;
                        rt.offsetMin = Vector2.zero;
                        rt.offsetMax = Vector2.zero;
                        rt.localScale = Vector3.one;
                        rt.SetAsFirstSibling();   // 放到最底层，别盖住进度条和文字
                    }
                }

                LogRect(tag, "after", rt, rootRt);
            }
            catch (Exception e) { MelonLogger.Msg("[LIF] force full error: " + e.Message); }
        }

        private static string Fmt(Vector2 v)
        {
            return v.x.ToString("F0") + "x" + v.y.ToString("F0");
        }

        private static void LogRect(string tag, string when, RectTransform rt, RectTransform rootRt)
        {
            try
            {
                MelonLogger.Msg("[LIF] " + tag + " " + when + ": rect=" + Fmt(rt.rect.size)
                    + " scale=" + rt.localScale.x.ToString("F2")
                    + " anchors=" + rt.anchorMin.x + "," + rt.anchorMin.y + "-" + rt.anchorMax.x + "," + rt.anchorMax.y
                    + " root=" + (rootRt != null ? Fmt(rootRt.rect.size) : "?")
                    + " parent=" + (rt.parent != null ? rt.parent.name : "null"));
            }
            catch (Exception) { }
        }

        private static int HideRivals(Transform root, GameObject keepGo)
        {
            int n = 0;
            try
            {
                if (root == null) return 0;
                var rootRt = root as RectTransform;
                Vector2 rootSize = (rootRt != null && rootRt.rect.width > 1f && rootRt.rect.height > 1f)
                    ? rootRt.rect.size : new Vector2(Screen.width, Screen.height);

                // 不限层级：游戏的原画层可能是 root 的子节点的子节点
                foreach (var img in root.GetComponentsInChildren<Image>(true))
                {
                    try
                    {
                        if (img == null || !img.enabled) continue;
                        if (keepGo != null && img.transform.IsChildOf(keepGo.transform)) continue;
                        if (!IsFullscreen(img.rectTransform, rootSize)) continue;
                        img.enabled = false;
                        n++;
                        if (n <= 4)
                            MelonLogger.Msg("[LIF] hide fullscreen image: " + img.gameObject.name
                                + " sprite=" + (img.sprite != null ? img.sprite.name : "null")
                                + " parent=" + (img.transform.parent != null ? img.transform.parent.name : "?"));
                    }
                    catch (Exception) { }
                }

                foreach (var raw in root.GetComponentsInChildren<RawImage>(true))
                {
                    try
                    {
                        if (raw == null || !raw.enabled) continue;
                        if (keepGo != null && raw.transform.IsChildOf(keepGo.transform)) continue;
                        if (!IsFullscreen(raw.rectTransform, rootSize)) continue;
                        raw.enabled = false;
                        n++;
                    }
                    catch (Exception) { }
                }
            }
            catch (Exception e) { MelonLogger.Msg("[LIF] hide rivals error: " + e.Message); }
            return n;
        }

        /// <summary>这个 UI 元素是不是铺满整屏（用来判断“谁在当背景”）。</summary>
        private static bool IsFullscreen(RectTransform rt, Vector2 rootSize)
        {
            if (rt == null) return false;
            if (rt.anchorMin.x <= 0.02f && rt.anchorMin.y <= 0.02f
                && rt.anchorMax.x >= 0.98f && rt.anchorMax.y >= 0.98f) return true;
            var s = rt.rect.size;
            return s.x >= rootSize.x * 0.85f && s.y >= rootSize.y * 0.8f;
        }

        private static void BuildOverlay(Transform root, Sprite spr, string tag)
        {
            try
            {
                var go = new GameObject("LIF_LoadingBg");
                var rt = go.AddComponent<RectTransform>();
                rt.SetParent(root, false);
                rt.anchorMin = Vector2.zero;
                rt.anchorMax = Vector2.one;
                rt.offsetMin = Vector2.zero;
                rt.offsetMax = Vector2.zero;
                rt.SetAsFirstSibling();   // 放在最底层，别盖住进度条和文字

                var img = go.AddComponent<Image>();
                img.sprite = spr;
                img.type = Image.Type.Simple;
                img.preserveAspect = false;
                img.raycastTarget = false;
                MelonLogger.Msg("[LIF] " + tag + ": built overlay image");
            }
            catch (Exception e) { MelonLogger.Msg("[LIF] overlay error: " + e.Message); }
        }

        // ---------- F7 看图：不用进游戏就能核对 LoadingImage 里的素材 ----------
        // 按 F7 打开第一张 → 再按 F7 关闭 → 再按 F7 打开第二张 → 关闭 …… 轮流下去。

        private static GameObject galleryGo;
        private static RawImage galleryRaw;
        private static Text galleryLabel;
        private static bool galleryOn = false;
        private static int galleryIdx = 0;

        public override void OnUpdate()
        {
            try
            {
                ReassertCover();   // loading 期间每帧压一次游戏原画层

                if (!Input.GetKeyDown(KeyCode.F7)) return;
                ToggleGallery();
            }
            catch (Exception e) { MelonLogger.Msg("[LIF] F7 error: " + e.Message); }
        }

        private static void ToggleGallery()
        {
            var files = Scan();
            if (files.Count == 0)
            {
                MelonLogger.Msg("[LIF] F7: no image in " + ResolveImgRoot());
                return;
            }

            if (galleryOn)
            {
                SetGalleryVisible(false);
                MelonLogger.Msg("[LIF] F7: closed");
                return;
            }

            if (galleryGo == null && !BuildGallery()) return;

            int i = galleryIdx % files.Count;
            Sprite spr = LoadSprite(files[i]);
            if (spr == null) return;

            galleryIdx = (i + 1) % files.Count;      // 下次按 F7 是下一张
            galleryRaw.texture = spr.texture;
            FitCover(galleryRaw, spr.texture, new Vector2(Screen.width, Screen.height));  // 铺满+裁切，不拉伸
            if (galleryLabel != null)
                galleryLabel.text = (i + 1) + " / " + files.Count + "    " + Path.GetFileName(files[i]);

            SetGalleryVisible(true);
            MelonLogger.Msg("[LIF] F7: show #" + (i + 1) + "/" + files.Count + "  " + Path.GetFileName(files[i]));
        }

        private static void SetGalleryVisible(bool on)
        {
            try
            {
                if (galleryGo != null) galleryGo.SetActive(on);
                galleryOn = on;
            }
            catch (Exception) { }
        }

        private static bool BuildGallery()
        {
            try
            {
                galleryGo = new GameObject("LIF_Gallery");
                UnityEngine.Object.DontDestroyOnLoad(galleryGo);

                var canvas = galleryGo.AddComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.sortingOrder = 31000;          // 盖住游戏 UI，但低于 FaturyLazyLoad 的开关条

                // 黑底
                var bg = new GameObject("bg");
                var bgRt = bg.AddComponent<RectTransform>();
                bgRt.SetParent(galleryGo.transform, false);
                bgRt.anchorMin = Vector2.zero;
                bgRt.anchorMax = Vector2.one;
                bgRt.offsetMin = Vector2.zero;
                bgRt.offsetMax = Vector2.zero;
                var bgImg = bg.AddComponent<Image>();
                bgImg.color = new Color(0f, 0f, 0f, 0.96f);
                bgImg.raycastTarget = false;

                // 图片本体
                var pic = new GameObject("pic");
                var picRt = pic.AddComponent<RectTransform>();
                picRt.SetParent(galleryGo.transform, false);
                picRt.anchorMin = Vector2.zero;
                picRt.anchorMax = Vector2.one;
                picRt.offsetMin = Vector2.zero;
                picRt.offsetMax = Vector2.zero;
                galleryRaw = pic.AddComponent<RawImage>();
                galleryRaw.raycastTarget = false;
                // 右下角序号 + 文件名
                Font font = null;
                foreach (var t in UnityEngine.Object.FindObjectsOfType<Text>())
                {
                    if (t != null && t.font != null) { font = t.font; break; }
                }
                if (font != null)
                {
                    var lb = new GameObject("label");
                    var lbRt = lb.AddComponent<RectTransform>();
                    lbRt.SetParent(galleryGo.transform, false);
                    lbRt.anchorMin = new Vector2(1f, 0f);
                    lbRt.anchorMax = new Vector2(1f, 0f);
                    lbRt.pivot = new Vector2(1f, 0f);
                    lbRt.anchoredPosition = new Vector2(-16f, 12f);
                    lbRt.sizeDelta = new Vector2(700f, 32f);
                    galleryLabel = lb.AddComponent<Text>();
                    galleryLabel.font = font;
                    galleryLabel.fontSize = 20;
                    galleryLabel.alignment = TextAnchor.LowerRight;
                    galleryLabel.color = new Color(1f, 1f, 1f, 0.85f);
                    galleryLabel.raycastTarget = false;
                }

                galleryGo.SetActive(false);
                MelonLogger.Msg("[LIF] F7 gallery built");
                return true;
            }
            catch (Exception e)
            {
                MelonLogger.Msg("[LIF] build gallery error: " + e.Message);
                return false;
            }
        }
    }

    [HarmonyPatch(typeof(UILoadingBig), "Init")]
    public static class PatchLoadingBig
    {
        [HarmonyPriority(Priority.Low)]   // 尽量排在 Fatury 的替换之后执行
        private static void Postfix(UILoadingBig __instance)
        {
            try
            {
                var bg = ((UILoadingBigBase)__instance).imgBG;
                LoadingMain.Apply(bg, __instance.transform, "Big", true);
            }
            catch (Exception e) { MelonLogger.Msg("[LIF] Big postfix error: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(UILoadingBigCacheFix), "Init")]
    public static class PatchLoadingBigCacheFix
    {
        [HarmonyPriority(Priority.Low)]
        private static void Postfix(UILoadingBigCacheFix __instance)
        {
            try
            {
                var bg = ((UILoadingBigCacheFixBase)__instance).imgBG;
                LoadingMain.Apply(bg, __instance.transform, "BigCacheFix", false);
            }
            catch (Exception e) { MelonLogger.Msg("[LIF] CacheFix postfix error: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(UILoadingCreateGame), "Init")]
    public static class PatchLoadingCreateGame
    {
        [HarmonyPriority(Priority.Low)]
        private static void Postfix(UILoadingCreateGame __instance)
        {
            try
            {
                var bg = ((UILoadingCreateGameBase)__instance).imgBG;
                LoadingMain.Apply(bg, __instance.transform, "CreateGame", false);
            }
            catch (Exception e) { MelonLogger.Msg("[LIF] CreateGame postfix error: " + e.Message); }
        }
    }
}
