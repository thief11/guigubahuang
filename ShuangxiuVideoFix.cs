using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using MelonLoader;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Video;

[assembly: MelonInfo(typeof(SXVFix.ModMain), "ShuangxiuVideoFix", "5.1.0", "local")]

namespace SXVFix
{
    public class ModMain : MelonMod
    {
        private static readonly HarmonyLib.Harmony H = new HarmonyLib.Harmony("sxv.fix");

        // 游戏根目录（自动定位，游戏文件夹改名/移动都不用改代码）
        private static readonly string GameDir = ResolveGameDir();

        // 视频根目录：<游戏根>\ModExportData\Shuangxiu 下的 mp4/webm/mov/avi，按文件名自然排序轮播。
        // 目录名不区分大小写：每次扫描时去 ModExportData 里找名字等于 Shuangxiu 的文件夹（忽略大小写），
        // 所以你把它改成 shuangxiu / SHUANGXIU 之类的都能认，Windows 本身也不区分大小写。
        private const string VideoFolderName = "Shuangxiu";

        private static string ResolveVideoRoot()
        {
            var baseDir = Path.Combine(GameDir, "ModExportData");
            try
            {
                if (Directory.Exists(baseDir))
                {
                    foreach (var d in Directory.GetDirectories(baseDir))
                    {
                        if (string.Equals(Path.GetFileName(d), VideoFolderName, StringComparison.OrdinalIgnoreCase))
                            return d;
                    }
                }
            }
            catch { }
            return Path.Combine(baseDir, VideoFolderName);
        }

        // 依次尝试：进程目录 → MelonLoader 记录的游戏目录 → 当前目录 → dll 所在目录（由 Mods 回退一层）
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
                var loc = typeof(ModMain).Assembly.Location;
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

            // 兜底：进程目录（哪怕 ModExportData 还没建）
            return cands.Count > 0 && !string.IsNullOrEmpty(cands[0]) ? cands[0] : AppDomain.CurrentDomain.BaseDirectory;
        }

        private static string ToFileUrl(string path)
        {
            return new Uri(path).AbsoluteUri;
        }

        private const float MaxPlaySeconds = 15f;

        private static readonly List<string> videoUrls = new List<string>();
        private static int videoIdx = 0;

        private static GameObject canvasGo;
        private static GameObject rawGo;
        private static RawImage rawImg;
        private static Image bgImg;
        private static AudioSource videoAudio;
        private static float videoVolume = 0.5f;   // 原始音量的一半
        private static VideoPlayer vp;
        private static RenderTexture rt;

        private static float playStart = -1f;
        private static bool pendingStart = false;
        private static float prepareTime = -1f;
        private static List<AudioSource> mutedSources = new List<AudioSource>();

        // 触发链状态
        public static float trainsClickTime = -1f;
        public static bool waitDrama = false;
        public static bool waitClick = false;

        public override void OnApplicationStart()
        {
            try { H.PatchAll(); }
            catch (Exception e) { MelonLogger.Msg("[SXV] attr patch failed: " + e.Message); }

            PatchClickMethods();
            ScanVideos();
            MelonLogger.Msg("[SXV] ready v5.1  game=" + GameDir);
            MelonLogger.Msg("[SXV] video root=" + ResolveVideoRoot());
        }

        // ---------- 剧情界面的点击钩子 ----------

        private static readonly string[] DramaTypes =
        {
            "UIDramaDialogue", "UIDramaSprite", "UIDramaBigTexture",
            "UIDramaDialogueBigTexture", "UIDramaSpriteSub", "UIDramaPotmon",
            "UIDramaLetter", "UIDramaSutraLetter", "UIDramaFortuitous",
            "UIDramaDialogueBless", "UIDramaDialogueHonor", "UIDramaHerdNPC"
        };

        private static void PatchClickMethods()
        {
            int ok = 0;
            var pre = new HarmonyMethod(typeof(ModMain).GetMethod("DramaClickPrefix", BindingFlags.Static | BindingFlags.Public));
            var preStr = new HarmonyMethod(typeof(ModMain).GetMethod("DramaNextPrefix", BindingFlags.Static | BindingFlags.Public));

            foreach (var tn in DramaTypes)
            {
                try
                {
                    var ty = AccessTools.TypeByName(tn);
                    if (ty == null) continue;
                    var m = AccessTools.Method(ty, "OnNextClick", new Type[] { });
                    if (m == null) continue;
                    H.Patch(m, pre);
                    ok++;
                }
                catch (Exception e) { MelonLogger.Msg("[SXV] hook " + tn + " skipped: " + e.Message); }
            }

            try
            {
                var m = AccessTools.Method(typeof(UIDramaBase), "NextDialogue", new Type[] { typeof(string) });
                if (m != null) { H.Patch(m, preStr); ok++; }
            }
            catch (Exception e) { MelonLogger.Msg("[SXV] hook NextDialogue skipped: " + e.Message); }

            MelonLogger.Msg("[SXV] drama click hooks = " + ok);
        }

        public static void DramaClickPrefix() { TriggerFromDrama("OnNextClick"); }

        public static void DramaNextPrefix(string next) { TriggerFromDrama("NextDialogue(" + next + ")"); }

        private static void TriggerFromDrama(string source)
        {
            try
            {
                if (!waitClick) return;
                waitClick = false;
                MelonLogger.Msg("[SXV] drama click (" + source + ") -> play video");
                PlayVideo();
            }
            catch (Exception e) { MelonLogger.Msg("[SXV] drama trigger error: " + e.Message); }
        }

        // ---------- 目录扫描 ----------

        private static string ToUrl(string path)
        {
            return "file:///" + path.Replace('\\', '/');
        }

        private static int NaturalCompare(string a, string b)
        {
            string na = Path.GetFileName(a);
            string nb = Path.GetFileName(b);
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
                    int c = string.CompareOrdinal(da, db);
                    if (c != 0) return c;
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

        private static void ScanVideos()
        {
            videoUrls.Clear();
            try
            {
                string root = ResolveVideoRoot();
                if (!Directory.Exists(root))
                {
                    MelonLogger.Msg("[SXV] root not found: " + root);
                    return;
                }

                var found = new List<string>();
                foreach (var f in Directory.GetFiles(root))
                {
                    string ext = Path.GetExtension(f).ToLowerInvariant();
                    if (ext != ".mp4" && ext != ".webm" && ext != ".mov" && ext != ".avi") continue;
                    found.Add(f);
                }
                found.Sort(NaturalCompare);

                foreach (var f in found)
                {
                    videoUrls.Add(ToUrl(f));
                    MelonLogger.Msg("[SXV] found video: " + Path.GetFileName(f));
                }

                MelonLogger.Msg("[SXV] videos loaded = " + videoUrls.Count);
            }
            catch (Exception e) { MelonLogger.Msg("[SXV] scan error: " + e.Message); }
        }

        private static string NextVideoUrl()
        {
            ScanVideos();   // 每次播放前重扫：增删改名 / 换存档后无需重启
            if (videoUrls.Count == 0)
            {
                MelonLogger.Msg("[SXV] no video found -> skip");
                return null;   // 没视频就不播，绝不兜底试播
            }
            int idx = videoIdx % videoUrls.Count;
            string u = videoUrls[idx];
            MelonLogger.Msg("[SXV] pick #" + (idx + 1) + "/" + videoUrls.Count);
            videoIdx = (idx + 1) % videoUrls.Count;
            return u;
        }

        // ---------- 播放器 ----------

        private static void EnsureCanvas()
        {
            if (canvasGo != null && vp != null) return;

            canvasGo = new GameObject("SXV_Canvas");
            UnityEngine.Object.DontDestroyOnLoad(canvasGo);
            var canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 32000;

            // 黑底：视频不占满时露出来的就是黑边
            var bgGo = new GameObject("SXV_Bg");
            bgGo.transform.SetParent(canvasGo.transform, false);
            bgImg = bgGo.AddComponent<Image>();
            bgImg.color = Color.black;
            bgImg.raycastTarget = false;
            var bgr = bgImg.rectTransform;
            bgr.anchorMin = new Vector2(0f, 0f);
            bgr.anchorMax = new Vector2(1f, 1f);
            bgr.offsetMin = new Vector2(0f, 0f);
            bgr.offsetMax = new Vector2(0f, 0f);

            rawGo = new GameObject("SXV_Raw");
            rawGo.transform.SetParent(canvasGo.transform, false);
            var raw = rawGo.AddComponent<RawImage>();
            rawImg = raw;
            raw.raycastTarget = false;

            rt = new RenderTexture(1920, 1080, 0);
            raw.texture = rt;

            vp = canvasGo.AddComponent<VideoPlayer>();
            vp.playOnAwake = false;
            vp.source = VideoSource.Url;
            vp.renderMode = VideoRenderMode.RenderTexture;
            vp.targetTexture = rt;
            vp.isLooping = false;

            try
            {
                var src = canvasGo.AddComponent<AudioSource>();
                videoAudio = src;
                src.playOnAwake = false;
                src.loop = false;
                src.volume = videoVolume;
                src.spatialBlend = 0f;
                MelonLogger.Msg("[SXV] step: audio source created");
            }
            catch (Exception e1) { MelonLogger.Msg("[SXV] add AudioSource failed: " + e1.Message); }

            try { vp.audioOutputMode = VideoAudioOutputMode.AudioSource; }
            catch (Exception e2) { MelonLogger.Msg("[SXV] set mode failed: " + e2.Message); }

            try { vp.controlledAudioTrackCount = 1; }
            catch (Exception e3) { MelonLogger.Msg("[SXV] set trackCount failed: " + e3.Message); }

            try { vp.EnableAudioTrack((ushort)0, true); }
            catch (Exception e4) { MelonLogger.Msg("[SXV] enable track failed: " + e4.Message); }

            try
            {
                if (videoAudio != null) { vp.SetTargetAudioSource((ushort)0, videoAudio); MelonLogger.Msg("[SXV] audio attached (AudioSource mode)"); }
            }
            catch (Exception e5)
            {
                MelonLogger.Msg("[SXV] set target failed: " + e5.Message);
                try { vp.audioOutputMode = VideoAudioOutputMode.Direct; MelonLogger.Msg("[SXV] -> Direct mode"); } catch (Exception) { }
            }
        }

        private static void RebuildRT(int w, int h)
        {
            try
            {
                if (w <= 0 || h <= 0) return;
                if (rt != null && rt.width == w && rt.height == h) return;

                try { if (vp != null) vp.targetTexture = null; } catch (Exception) { }
                try { if (rawImg != null) rawImg.texture = null; } catch (Exception) { }
                try { if (rt != null) { rt.Release(); UnityEngine.Object.Destroy(rt); } } catch (Exception) { }

                rt = new RenderTexture(w, h, 0);
                if (rawImg != null) rawImg.texture = rt;
                if (vp != null) vp.targetTexture = rt;
                MelonLogger.Msg("[SXV] RT -> " + w + "x" + h);
            }
            catch (Exception e) { MelonLogger.Msg("[SXV] RT error: " + e.Message); }
        }

        private static void ApplyLayout()
        {
            try
            {
                if (rawImg == null) return;
                float vw = 1920f, vh = 1080f;
                try { if (vp != null && vp.width > 0 && vp.height > 0) { vw = vp.width; vh = vp.height; } } catch (Exception) { }
                float va = vw / vh;

                float sw = Screen.width;
                float sh = Screen.height;
                if (sw <= 1f || sh <= 1f) { sw = 1920f; sh = 1080f; }
                float sa = sw / sh;

                float w, h;
                if (va > sa) { w = sw; h = sw / va; }        // 视频更宽 -> 左右顶满，上下留黑边
                else { h = sh; w = sh * va; }                 // 视频更高 -> 上下顶满，左右留黑边

                var r = rawImg.rectTransform;
                r.anchorMin = new Vector2(0.5f, 0.5f);
                r.anchorMax = new Vector2(0.5f, 0.5f);
                r.pivot = new Vector2(0.5f, 0.5f);
                r.anchoredPosition = Vector2.zero;
                r.sizeDelta = new Vector2(w, h);

                MelonLogger.Msg("[SXV] layout video " + vw + "x" + vh + " -> " + w.ToString("F0") + "x" + h.ToString("F0"));
            }
            catch (Exception e) { MelonLogger.Msg("[SXV] layout error: " + e.Message); }
        }

        private static void ApplyVolume(float v)
        {
            try { if (videoAudio != null) videoAudio.volume = v; } catch (Exception) { }
            try
            {
                if (vp != null && vp.audioOutputMode == VideoAudioOutputMode.Direct)
                {
                    vp.SetDirectAudioVolume((ushort)0, v);
                    vp.SetDirectAudioMute((ushort)0, v <= 0.001f);
                }
            }
            catch (Exception) { }
        }

        public static void PlayVideo()
        {
            try
            {
                if (playStart >= 0f && (Time.time - playStart) < 0.5f) return;   // 防同一次触发重复进入

                // 先确认目录里真有视频，再动画面：没有视频就什么都不做，不留黑屏
                string url = NextVideoUrl();
                if (string.IsNullOrEmpty(url))
                {
                    MelonLogger.Msg("[SXV] play skipped: no video in " + ResolveVideoRoot());
                    return;
                }

                EnsureCanvas();
                try { vp.url = url; } catch (Exception) { }
                try { vp.time = 0; } catch (Exception) { }

                if (rawImg != null) rawImg.enabled = false;   // 先藏住，避免上一段的残帧闪现
                canvasGo.SetActive(true);

                ApplyVolume(videoVolume);
                MuteGameAudio();
                playStart = Time.time;
                pendingStart = true;
                prepareTime = Time.time;
                try { vp.Prepare(); }
                catch (Exception) { vp.Play(); pendingStart = false; }
                MelonLogger.Msg("[SXV] preparing " + url);
            }
            catch (Exception e) { MelonLogger.Msg("[SXV] play error: " + e); }
        }

        private static void HideVideo()
        {
            playStart = -1f;
            pendingStart = false;
            RestoreGameAudio();
            try
            {
                if (rawImg != null) rawImg.enabled = false;
                if (vp != null) vp.Stop();
                if (canvasGo != null) canvasGo.SetActive(false);
            }
            catch (Exception e) { MelonLogger.Msg("[SXV] hide error: " + e.Message); }
        }

        private static void ToggleVideoManual()
        {
            if (canvasGo == null || vp == null) { PlayVideo(); return; }
            if (playStart >= 0f) { HideVideo(); MelonLogger.Msg("[SXV] manual -> off"); return; }
            PlayVideo();
        }

        // ---------- 游戏音频静音 ----------

        private static void MuteGameAudio()
        {
            RestoreGameAudio(false);
            try
            {
                var all = UnityEngine.Object.FindObjectsOfType<AudioSource>();
                int n = 0;
                foreach (var a in all)
                {
                    if (a == null) continue;
                    try
                    {
                        if (canvasGo != null && a.gameObject == canvasGo) continue;   // 别静音自己的音源
                        if (a.mute) continue;
                        a.mute = true;
                        mutedSources.Add(a);
                        n++;
                    }
                    catch (Exception) { }
                }
                MelonLogger.Msg("[SXV] game audio muted, sources = " + n);
            }
            catch (Exception e) { MelonLogger.Msg("[SXV] mute error: " + e.Message); }
        }

        private static void RestoreGameAudio(bool log = true)
        {
            if (mutedSources.Count == 0) return;
            int n = 0;
            foreach (var a in mutedSources)
            {
                try { if (a != null) { a.mute = false; n++; } } catch (Exception) { }
            }
            mutedSources.Clear();
            if (log && n > 0) MelonLogger.Msg("[SXV] game audio restored, sources = " + n);
        }

        // ---------- 界面判定 ----------

        public static bool AdvanceInputDown()
        {
            if (Input.GetMouseButtonDown(0)) return true;
            if (Input.GetKeyDown(KeyCode.Space)) return true;
            if (Input.GetKeyDown(KeyCode.Return)) return true;
            if (Input.GetKeyDown(KeyCode.KeypadEnter)) return true;
            return false;
        }

        public static bool IsDramaUIVisible()
        {
            try
            {
                if (g.ui == null) return false;
                var types = UIType.allUIType;
                if (types == null) return false;
                foreach (var tt in types)
                {
                    if (tt == null) continue;
                    string n = null;
                    try { n = tt.uiName; } catch (Exception) { continue; }
                    if (string.IsNullOrEmpty(n)) continue;
                    if (!n.StartsWith("Drama")) continue;
                    UIBase ui = null;
                    try { ui = g.ui.GetUI(tt); } catch (Exception) { continue; }
                    if (ui == null) continue;
                    try { if (ui.gameObject.activeInHierarchy) return true; } catch (Exception) { }
                }
            }
            catch (Exception) { }
            return false;
        }

        // ---------- 主循环 ----------

        public override void OnUpdate()
        {
            // 视频元数据就绪 -> 按真实分辨率建 RT 再播放（避免竖屏被拉伸）
            try
            {
                if (pendingStart)
                {
                    bool prepared = false;
                    int vw = 0, vh = 0;
                    try { prepared = vp != null && vp.isPrepared; if (prepared) { vw = (int)vp.width; vh = (int)vp.height; } } catch (Exception) { }
                    float waited = Time.time - prepareTime;
                    if (prepared || waited > 3f)
                    {
                        if (prepared) RebuildRT(vw, vh);
                        pendingStart = false;
                        playStart = Time.time;
                        try { vp.Play(); } catch (Exception) { }
                        ApplyVolume(videoVolume);
                        MelonLogger.Msg("[SXV] play started (prepared=" + prepared + ", waited=" + waited.ToString("F2") + "s)");
                    }
                }
            }
            catch (Exception e) { MelonLogger.Msg("[SXV] prepare wait error: " + e.Message); }

            // 首帧到位后才显示画面
            try
            {
                if (playStart >= 0f && rawImg != null && !rawImg.enabled)
                {
                    bool hasFrame = false;
                    try { hasFrame = vp != null && vp.frame > 0; } catch (Exception) { }
                    if (hasFrame) { ApplyLayout(); rawImg.enabled = true; }
                }
            }
            catch (Exception) { }

            try { if (Input.GetKeyDown(KeyCode.F8)) ToggleVideoManual(); }
            catch (Exception e) { MelonLogger.Msg("[SXV] key error: " + e.Message); }

            // 播放中滚轮调节音量
            try
            {
                if (playStart >= 0f)
                {
                    float wheel = 0f;
                    try { wheel = Input.mouseScrollDelta.y; } catch (Exception) { }
                    if (Math.Abs(wheel) > 0.01f)
                    {
                        videoVolume = Mathf.Clamp(videoVolume + wheel * 0.05f, 0f, 1f);
                        ApplyVolume(videoVolume);
                        MelonLogger.Msg("[SXV] volume = " + (videoVolume * 100f).ToString("F0") + "%");
                    }
                }
            }
            catch (Exception e) { MelonLogger.Msg("[SXV] wheel error: " + e.Message); }

            // ESC / 右键退出播放
            try
            {
                if (playStart >= 0f && (Input.GetKeyDown(KeyCode.Escape) || Input.GetMouseButtonDown(1)))
                {
                    MelonLogger.Msg("[SXV] ESC/right-click -> stop video");
                    HideVideo();
                }
            }
            catch (Exception e) { MelonLogger.Msg("[SXV] exit-key error: " + e.Message); }

            // 等待剧情界面里的第一次点击
            try
            {
                if (waitClick && AdvanceInputDown() && IsDramaUIVisible())
                {
                    waitClick = false;
                    MelonLogger.Msg("[SXV] click inside drama (input path) -> play video");
                    PlayVideo();
                }
            }
            catch (Exception e) { MelonLogger.Msg("[SXV] click error: " + e.Message); }

            // 播完自动关闭
            try
            {
                if (playStart >= 0f && !pendingStart)
                {
                    float elapsed = Time.time - playStart;
                    bool done = false;
                    long fr = -1; ulong fc = 0; bool playing = false;
                    try
                    {
                        if (vp != null)
                        {
                            fc = vp.frameCount;
                            fr = vp.frame;
                            playing = vp.isPlaying;
                            if (fc > 0 && fr >= (long)fc - 1) done = true;
                            else if (elapsed > 0.5f && !playing) done = true;
                        }
                    }
                    catch (Exception) { }

                    if (done || elapsed > MaxPlaySeconds)
                    {
                        MelonLogger.Msg("[SXV] video end -> hide (frame=" + fr + "/" + fc + " playing=" + playing + " t=" + elapsed.ToString("F1") + "s)");
                        HideVideo();
                    }
                }
            }
            catch (Exception) { }
        }
    }

    // 玩家发起"找人双修"
    [HarmonyPatch(typeof(UnitActionRoleTrains), "PlayerToNPCAction")]
    public static class TrainsWatch
    {
        public static void Prefix(UnitActionRoleTrains __instance)
        {
            ModMain.trainsClickTime = Time.time;
            ModMain.waitDrama = false;
            ModMain.waitClick = false;
            MelonLogger.Msg("[SXV] >>> player started trains(shuangxiu)");
        }
    }

    // 过程面板的判定行：chenggongbg = 对方同意
    [HarmonyPatch(typeof(UIActionCourseInfo), "AddInfo")]
    public static class AddInfoWatch
    {
        public static void Prefix(string textLog, string imgName, float time, bool isJudge)
        {
            MelonLogger.Msg("[SXV] AddInfo judge=" + isJudge + " img=" + imgName);
            if (string.IsNullOrEmpty(imgName)) return;

            if (imgName.Contains("shibaibg"))
            {
                ModMain.trainsClickTime = -1f;
                MelonLogger.Msg("[SXV] refused -> reset");
                return;
            }
            if (!imgName.Contains("chenggongbg")) return;

            bool isTrains = ModMain.trainsClickTime >= 0f && (Time.time - ModMain.trainsClickTime) < 20f;
            if (!isTrains) { MelonLogger.Msg("[SXV] success bg but not trains -> ignore"); return; }

            ModMain.trainsClickTime = -1f;
            ModMain.waitDrama = true;
            ModMain.waitClick = false;
            MelonLogger.Msg("[SXV] agreed -> wait for drama (nothing playing)");
        }
    }

    // 剧情界面出现
    [HarmonyPatch(typeof(UIDramaBase), "UpdateUI", new Type[] { })]
    public static class DramaWatch
    {
        private static int lastDramaId = -1;

        public static void Postfix(UIDramaBase __instance)
        {
            try
            {
                var it = __instance.item;
                if (it == null) return;
                if (it.id == lastDramaId) return;
                lastDramaId = it.id;
                MelonLogger.Msg("[SXV] drama id=" + it.id + " ui=" + __instance.GetType().Name);

                if (ModMain.waitDrama)
                {
                    ModMain.waitDrama = false;
                    ModMain.waitClick = true;
                    MelonLogger.Msg("[SXV] drama shown -> waiting for your click");
                }
            }
            catch (Exception) { }
        }
    }
}






