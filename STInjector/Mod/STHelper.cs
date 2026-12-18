// STHelper: in-game value editor for Supermarket Together.
// Loaded by STInjector (Mono injection). Entry point: STHelper.Loader.Load()
// Everything goes through reflection and the game's own network setters, so values
// sync to all players and save normally. Host-only for store values.
using System;
using System.IO;
using System.Reflection;
using System.Threading;
using UnityEngine;

namespace STHelper
{
    // Log file: %USERPROFILE%\AppData\LocalLow\DDTNL\Supermarket Together\STHelper.log
    public static class Log
    {
        static readonly object lk = new object();
        static string path;
        public static string FilePath { get { return path; } }

        public static void Init()
        {
            try
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                                       "AppData", "LocalLow", "DDTNL", "Supermarket Together");
                Directory.CreateDirectory(dir);
                path = Path.Combine(dir, "STHelper.log");
                File.WriteAllText(path, "==== STHelper " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ====\r\n");
            }
            catch { }
        }

        public static void W(string msg)
        {
            if (path == null) return;
            try
            {
                lock (lk)
                    File.AppendAllText(path, DateTime.Now.ToString("HH:mm:ss.fff") +
                        " [T" + Thread.CurrentThread.ManagedThreadId + "] " + msg + "\r\n");
            }
            catch { }
        }
    }

    public static class Loader
    {
        const string Marker = "STHelper.Loaded";
        static GameObject holder;
        static int created;

        // Called by the injector on ITS OWN thread. Do no Unity work here: only subscribe to
        // callbacks that Unity raises on the main thread, then return so the thread can detach.
        public static void Load()
        {
            Log.Init();
            Log.W("Load() called on injector thread. Mono runtime " + Environment.Version);
            if (AppDomain.CurrentDomain.GetData(Marker) != null)
            {
                Log.W("Already loaded in this game session; ignoring second injection.");
                return;
            }
            AppDomain.CurrentDomain.SetData(Marker, true);
            Application.logMessageReceivedThreaded += OnUnityLog;
            Application.onBeforeRender += OnMainThread;
            Canvas.willRenderCanvases += OnMainThread;
            UnityEngine.SceneManagement.SceneManager.activeSceneChanged += OnSceneChanged;
            Log.W("Waiting for the main thread (next frame).");
        }

        static void OnSceneChanged(UnityEngine.SceneManagement.Scene a, UnityEngine.SceneManagement.Scene b)
        {
            Log.W("Scene changed to '" + b.name + "'");
            OnMainThread();
        }

        static void OnMainThread()
        {
            if (Interlocked.CompareExchange(ref created, 1, 0) != 0) return;
            try
            {
                Application.onBeforeRender -= OnMainThread;
                Canvas.willRenderCanvases -= OnMainThread;
                var go = new GameObject("STHelper");
                go.AddComponent<HelperWindow>();
                UnityEngine.Object.DontDestroyOnLoad(go);
                holder = go;
                Log.W("Window created on main thread. Press F8 to toggle.");
                Debug.Log("[STHelper] loaded. Press F8 to toggle the window.");
            }
            catch (Exception e)
            {
                Log.W("Create failed: " + e);
                created = 0;
            }
        }

        static void OnUnityLog(string condition, string stack, LogType type)
        {
            if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
                Log.W("UNITY " + type + ": " + condition + (string.IsNullOrEmpty(stack) ? "" : "\r\n    " + stack.Trim().Replace("\n", "\r\n    ")));
        }

        public static void Unload()
        {
            Log.W("Unload requested.");
            UnityEngine.SceneManagement.SceneManager.activeSceneChanged -= OnSceneChanged;
            if (holder != null) UnityEngine.Object.Destroy(holder);
            holder = null;
        }
    }
    // (Unload keeps the "loaded" marker so a second injection in the same session stays a no-op.)

    internal static class G
    {
        const BindingFlags BF = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        public static Type T(string name) { return Type.GetType(name + ", Assembly-CSharp"); }

        public static object Instance(string typeName)
        {
            var t = T(typeName);
            if (t == null) return null;
            var f = t.GetField("Instance", BF);
            return f != null ? f.GetValue(null) : null;
        }

        public static object Get(object o, string field)
        {
            if (o == null) return null;
            var f = o.GetType().GetField(field, BF);
            return f != null ? f.GetValue(o) : null;
        }

        // Prefer Mirror's generated "Network<field>" property: it marks the SyncVar dirty
        // so the change reaches every client and fires the game's UI hooks.
        public static void SetSync(object o, string field, object value)
        {
            if (o == null) return;
            var p = o.GetType().GetProperty("Network" + field, BF);
            if (p != null && p.CanWrite) { p.SetValue(o, value, null); return; }
            var f = o.GetType().GetField(field, BF);
            if (f != null) f.SetValue(o, value);
        }

        public static object Call(object o, string method, params object[] args)
        {
            if (o == null) return null;
            foreach (var m in o.GetType().GetMethods(BF))
                if (m.Name == method && m.GetParameters().Length == args.Length)
                    return m.Invoke(o, args);
            throw new MissingMethodException(o.GetType().Name, method);
        }

        public static bool IsHost
        {
            get
            {
                var ns = Type.GetType("Mirror.NetworkServer, Mirror");
                if (ns == null) return false;
                var p = ns.GetProperty("active", BF);
                return p != null && (bool)p.GetValue(null, null);
            }
        }
    }

    public partial class HelperWindow : MonoBehaviour
    {
        bool show = true;
        Rect win = new Rect(40, 40, 520, 620);
        Vector2 scroll;
        string status = "";
        float statusTime = -100f;
        int tab;
        static readonly string[] Tabs = { "Money", "Player", "Employees", "Customers", "Store", "Time", "Tokens", "Misc" };

        string moneyIn = "10000";
        string xpIn = "1000";
        string pointsIn = "1";
        string rerollIn = "5";

        CursorLockMode prevLock;
        bool prevVisible;

        void Update()
        {
            try
            {
                if (Input.GetKeyDown(KeyCode.F9)) SetNoclip(!noclip);
                ApplyMovementMults();
                FeatureStep();
                BuildStep();
                FlyStep();
            }
            catch (Exception e) { Log.W("Fly update error: " + e.Message); }

            bool toggle = false;
            try { toggle = Input.GetKeyDown(KeyCode.F8); } catch { }
            if (toggle) SetShown(!show);
        }

        void SetShown(bool v)
        {
            if (v == show) return;
            show = v;
            if (show) { prevLock = Cursor.lockState; prevVisible = Cursor.visible; }
            else { Cursor.lockState = prevLock; Cursor.visible = prevVisible; }
        }

        void LateUpdate()
        {
            if (!show) return;
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }

        // ================= Theme =================
        static Color Hex(int v, float a = 1f) { return new Color(((v >> 16) & 255) / 255f, ((v >> 8) & 255) / 255f, (v & 255) / 255f, a); }
        static readonly Color cBg = Hex(0x14161B), cCard = Hex(0x1D2027), cCardEdge = Hex(0x2A2E38),
            cRaised = Hex(0x272B35), cHover = Hex(0x323744), cPress = Hex(0x3B4150),
            cAccent = Hex(0x4C9EFF), cAccentHi = Hex(0x6FB2FF), cGreen = Hex(0x3DDC84), cGreenDim = Hex(0x1F5C3C),
            cRed = Hex(0xFF5C5C), cRedDim = Hex(0x5C2424), cOrange = Hex(0xFFB347),
            cText = Hex(0xE8EAF0), cMuted = Hex(0x8B91A1), cTrack = Hex(0x2E3340);

        bool stylesReady;
        Texture2D tWhite;
        GUIStyle sWindow, sTitle, sTitleSub, sTab, sTabOn, sCard, sHeader, sLabel, sValue, sBig, sMuted,
                 sBtn, sBtnAccent, sBtnDanger, sBtnDangerSmall, sBtnSmall, sField, sOn, sOff, sSlider, sThumb, sBadgeGreen, sBadgeOrange, sStatus, sClose;

        static Texture2D Tex(Color c)
        {
            var t = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave };
            t.SetPixel(0, 0, c); t.Apply(); return t;
        }
        static Texture2D Edged(Color fill, Color edge)
        {
            var t = new Texture2D(3, 3) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point };
            for (int x = 0; x < 3; x++) for (int y = 0; y < 3; y++) t.SetPixel(x, y, x == 1 && y == 1 ? fill : edge);
            t.Apply(); return t;
        }
        static Texture2D Underlined(Color fill, Color line)
        {
            var t = new Texture2D(1, 6) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point };
            for (int y = 0; y < 6; y++) t.SetPixel(0, y, y < 2 ? line : fill);   // y=0 is the bottom row
            t.Apply(); return t;
        }
        static GUIStyle Text(int size, Color c, FontStyle fs = FontStyle.Normal, TextAnchor a = TextAnchor.MiddleLeft)
        {
            var s = new GUIStyle { fontSize = size, fontStyle = fs, alignment = a, richText = true, wordWrap = false };
            s.normal.textColor = c; s.padding = new RectOffset(2, 2, 2, 2);
            return s;
        }
        static GUIStyle Button(Color n, Color h, Color p, Color txt, int size = 13)
        {
            var s = new GUIStyle { fontSize = size, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            s.normal.background = Tex(n); s.hover.background = Tex(h); s.active.background = Tex(p);
            s.normal.textColor = s.hover.textColor = s.active.textColor = txt;
            s.padding = new RectOffset(10, 10, 7, 7); s.margin = new RectOffset(3, 3, 3, 3);
            return s;
        }

        void BuildStyles()
        {
            tWhite = Tex(Color.white);
            sWindow = new GUIStyle { padding = new RectOffset(14, 14, 10, 10), border = new RectOffset(1, 1, 1, 1) };
            sWindow.normal.background = sWindow.onNormal.background = Edged(cBg, cCardEdge);

            sTitle = Text(16, cText, FontStyle.Bold);
            sTitleSub = Text(11, cMuted);
            sClose = Button(cBg, cRedDim, cRed, cMuted, 14); sClose.padding = new RectOffset(0, 0, 2, 4);

            sTab = new GUIStyle { fontSize = 13, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, border = new RectOffset(0, 0, 0, 2) };
            sTab.padding = new RectOffset(8, 8, 9, 10); sTab.margin = new RectOffset(0, 0, 0, 0);
            sTab.normal.background = Underlined(cBg, cCardEdge); sTab.hover.background = Underlined(cCard, cCardEdge);
            sTab.normal.textColor = cMuted; sTab.hover.textColor = cText;
            sTabOn = new GUIStyle(sTab);
            sTabOn.normal.background = sTabOn.hover.background = Underlined(cBg, cAccent);
            sTabOn.normal.textColor = sTabOn.hover.textColor = cText;

            sCard = new GUIStyle { padding = new RectOffset(12, 12, 10, 12), margin = new RectOffset(0, 0, 8, 0), border = new RectOffset(1, 1, 1, 1) };
            sCard.normal.background = Edged(cCard, cCardEdge);

            sHeader = Text(11, cAccent, FontStyle.Bold);
            sLabel = Text(13, cText);
            sValue = Text(13, cText, FontStyle.Bold, TextAnchor.MiddleRight);
            sBig = Text(26, cGreen, FontStyle.Bold);
            sMuted = Text(11, cMuted); sMuted.wordWrap = true;

            sBtn = Button(cRaised, cHover, cPress, cText);
            sBtnSmall = Button(cRaised, cHover, cPress, cText, 12); sBtnSmall.padding = new RectOffset(6, 6, 4, 4);
            sBtnAccent = Button(cAccent, cAccentHi, Hex(0x3A80D6), Hex(0x0B1220));
            sBtnDanger = Button(cRedDim, Hex(0x7A2E2E), cRed, Hex(0xFFD6D6));
            sBtnDangerSmall = Button(cRedDim, Hex(0x7A2E2E), cRed, Hex(0xFFD6D6), 12); sBtnDangerSmall.padding = new RectOffset(6, 6, 4, 4);
            sOn = Button(cGreen, Hex(0x5BE89A), Hex(0x2FB56C), Hex(0x0B2014), 12);
            sOff = Button(cRaised, cHover, cPress, cMuted, 12);

            sField = new GUIStyle { fontSize = 13, alignment = TextAnchor.MiddleLeft, padding = new RectOffset(8, 8, 7, 7), margin = new RectOffset(3, 3, 3, 3), border = new RectOffset(1, 1, 1, 1) };
            sField.normal.background = sField.hover.background = Edged(Hex(0x111318), cCardEdge);
            sField.focused.background = Edged(Hex(0x111318), cAccent);
            sField.normal.textColor = sField.hover.textColor = sField.focused.textColor = cText;

            sSlider = new GUIStyle { fixedHeight = 6, margin = new RectOffset(6, 6, 12, 10) };
            sSlider.normal.background = Tex(cTrack);
            sThumb = new GUIStyle { fixedWidth = 14, fixedHeight = 6, overflow = new RectOffset(0, 0, 5, 5) };
            sThumb.normal.background = Tex(cAccent); sThumb.hover.background = sThumb.active.background = Tex(cAccentHi);

            sBadgeGreen = Text(11, Hex(0x0B2014), FontStyle.Bold, TextAnchor.MiddleCenter);
            sBadgeGreen.normal.background = Tex(cGreen); sBadgeGreen.padding = new RectOffset(8, 8, 3, 3);
            sBadgeOrange = new GUIStyle(sBadgeGreen); sBadgeOrange.normal.background = Tex(cOrange); sBadgeOrange.normal.textColor = Hex(0x2A1A00);

            sStatus = Text(12, cMuted);
            stylesReady = true;
        }

        void OnGUI()
        {
            if (!show) return;
            if (!stylesReady) BuildStyles();
            GUI.skin.settings.cursorColor = cAccent;
            GUI.skin.settings.selectionColor = Hex(0x4C9EFF, 0.35f);
            win.x = Mathf.Clamp(win.x, 0, Mathf.Max(0, Screen.width - win.width));
            win.y = Mathf.Clamp(win.y, 0, Mathf.Max(0, Screen.height - 60));
            win = GUI.Window(0x5717, win, Draw, GUIContent.none, sWindow);
        }

        // ================= Widgets =================
        void BeginCard(string title)
        {
            GUILayout.BeginVertical(sCard);
            if (title != null) { GUILayout.Label(title.ToUpperInvariant(), sHeader); GUILayout.Space(4); }
        }
        void EndCard() { GUILayout.EndVertical(); }

        void Row(string label, string value)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, sLabel);
            GUILayout.FlexibleSpace();
            GUILayout.Label(value, sValue);
            GUILayout.EndHorizontal();
        }

        bool Switch(string label, bool on)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, sLabel, GUILayout.Height(28));
            GUILayout.FlexibleSpace();
            bool clicked = GUILayout.Button(on ? "ON" : "OFF", on ? sOn : sOff, GUILayout.Width(64), GUILayout.Height(26));
            GUILayout.EndHorizontal();
            return clicked ? !on : on;
        }

        float Slider(string label, float v, float min, float max, string fmt, float step, float reset)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, sLabel, GUILayout.Width(120));
            v = GUILayout.HorizontalSlider(v, min, max, sSlider, sThumb, GUILayout.ExpandWidth(true));
            v = Mathf.Round(v / step) * step;
            GUILayout.Label(fmt.Replace("{v}", v.ToString(step < 1f ? "0.0" : "0")), sValue, GUILayout.Width(44));
            if (GUILayout.Button("Reset", sBtnSmall, GUILayout.Width(52))) v = reset;
            GUILayout.EndHorizontal();
            return v;
        }

        // Text field + action button on one row. Returns true when the button is pressed.
        bool FieldButton(ref string text, string button, GUIStyle style)
        {
            GUILayout.BeginHorizontal();
            text = GUILayout.TextField(text, sField, GUILayout.ExpandWidth(true));
            bool b = GUILayout.Button(button, style, GUILayout.Width(150));
            GUILayout.EndHorizontal();
            return b;
        }

        void Stat(string label, string value)
        {
            GUILayout.BeginVertical();
            GUILayout.Label(label.ToUpperInvariant(), sMuted);
            GUILayout.Label(value, Text(18, cText, FontStyle.Bold));
            GUILayout.EndVertical();
        }

        void Bar(float frac, Color c)
        {
            var r = GUILayoutUtility.GetRect(10, 8, GUILayout.ExpandWidth(true));
            r.x += 3; r.width -= 6;
            var old = GUI.color;
            GUI.color = cTrack; GUI.DrawTexture(r, tWhite);
            GUI.color = c; GUI.DrawTexture(new Rect(r.x, r.y, r.width * Mathf.Clamp01(frac), r.height), tWhite);
            GUI.color = old;
        }

        void Muted(string text) { GUILayout.Label(text, sMuted); }

        static float F(object o) { return o is float ? (float)o : 0f; }
        static int I(object o) { return o is int ? (int)o : 0; }

        string lastError;

        void Start() { Log.W("HelperWindow.Start (first frame). Host=" + G.IsHost); }
        void OnDestroy()
        {
            if (noclip) SetNoclip(false);
            speedMult = 1f; jumpMult = 1f; ApplyMovementMults();
            FeaturesRestore();
            Log.W("HelperWindow destroyed.");
        }

        // ================= Window =================
        void Draw(int id)
        {
            try { DrawInner(); }
            catch (Exception e)
            {
                var msg = (e.InnerException ?? e).ToString();
                if (msg != lastError) { lastError = msg; Log.W("Draw error: " + msg); }
                GUILayout.Label("<color=#FF5C5C>Error (see STHelper.log): " + (e.InnerException ?? e).Message + "</color>", sMuted);
            }
            GUI.DragWindow(new Rect(0, 0, win.width - 40, 44));
        }

        void DrawInner()
        {
            // Title bar
            GUILayout.BeginHorizontal(GUILayout.Height(30));
            GUILayout.Label("<color=#4C9EFF>■</color> Supermarket Together <color=#8B91A1>Helper</color>", sTitle);
            GUILayout.FlexibleSpace();
            GUILayout.Label("F8", sTitleSub);
            if (GUILayout.Button("×", sClose, GUILayout.Width(26), GUILayout.Height(24))) SetShown(false);
            GUILayout.EndHorizontal();
            GUILayout.Space(6);

            // Tab bar
            for (int row = 0; row * 4 < Tabs.Length; row++)
            {
                GUILayout.BeginHorizontal();
                for (int i = row * 4; i < Math.Min(Tabs.Length, row * 4 + 4); i++)
                    if (GUILayout.Button(Tabs[i], i == tab ? sTabOn : sTab, GUILayout.ExpandWidth(true))) { tab = i; scroll = Vector2.zero; }
                GUILayout.EndHorizontal();
            }

            // Page
            scroll = GUILayout.BeginScrollView(scroll, GUIStyle.none, GUIStyle.none, GUILayout.ExpandHeight(true));
            switch (tab)
            {
                case 0: PageMoney(); break;
                case 1: PagePlayer(); break;
                case 2: PageEmployees(); break;
                case 3: PageCustomers(); break;
                case 4: PageStore(); break;
                case 5: PageTime(); break;
                case 6: PageTokens(); break;
                default: PageMisc(); break;
            }
            GUILayout.Space(6);
            GUILayout.EndScrollView();

            // Status bar
            if (status != loggedStatus)
            {
                loggedStatus = status; statusTime = Time.unscaledTime;
                if (status.Length > 0) Log.W("Action: " + status);
            }
            float age = Time.unscaledTime - statusTime;
            GUILayout.BeginHorizontal(GUILayout.Height(22));
            if (status.Length > 0 && age < 6f)
                GUILayout.Label("<color=#3DDC84>●</color>  " + status, sStatus);
            else
                GUILayout.Label(G.IsHost ? "Ready · host" : "Ready", sStatus);
            GUILayout.FlexibleSpace();
            GUILayout.Label("F9 noclip", sStatus);
            GUILayout.EndHorizontal();
        }

        bool NeedStore(object gd)
        {
            if (gd != null) return true;
            BeginCard("Not in a store");
            Muted("Load into a store first. These values appear once the game data exists.");
            EndCard();
            return false;
        }

        void HostBadge(bool host)
        {
            GUILayout.Space(8);
            GUILayout.BeginHorizontal();
            GUILayout.Label(host ? "HOST" : "CLIENT", host ? sBadgeGreen : sBadgeOrange);
            GUILayout.Space(6);
            Muted(host ? "Changes sync to every player in your store." : "Only the host can change store values.");
            GUILayout.EndHorizontal();
        }

        // ---------------- Money ----------------
        void PageMoney()
        {
            var gd = G.Instance("GameData");
            if (!NeedStore(gd)) return;
            bool host = G.IsHost;
            HostBadge(host);
            GUI.enabled = host;

            float funds = F(G.Get(gd, "gameFunds"));
            BeginCard("Store funds");
            GUILayout.Label(string.Format("${0:N2}", funds), sBig);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("+1K", sBtn)) AddMoney(gd, 1000);
            if (GUILayout.Button("+10K", sBtn)) AddMoney(gd, 10000);
            if (GUILayout.Button("+100K", sBtn)) AddMoney(gd, 100000);
            if (GUILayout.Button("+1M", sBtn)) AddMoney(gd, 1000000);
            GUILayout.EndHorizontal();
            if (FieldButton(ref moneyIn, "Set money", sBtnAccent))
            {
                float target;
                if (float.TryParse(moneyIn, out target)) AddMoney(gd, target - funds);
                else status = "Enter a number";
            }
            EndCard();

            int xp = I(G.Get(gd, "gameFranchiseExperience"));
            int pts = I(G.Get(gd, "gameFranchisePoints"));
            int lvl = I(G.Get(gd, "gameFranchiseLevel"));
            BeginCard("Franchise");
            GUILayout.BeginHorizontal();
            Stat("Level", lvl.ToString());
            Stat("XP", xp.ToString("N0"));
            Stat("Points", pts.ToString("N0"));
            GUILayout.EndHorizontal();
            GUILayout.Space(4);
            if (FieldButton(ref xpIn, "Add XP", sBtn))
            {
                int v;
                if (int.TryParse(xpIn, out v)) { G.SetSync(gd, "gameFranchiseExperience", xp + v); status = "XP +" + v.ToString("N0"); }
                else status = "Enter a whole number";
            }
            if (FieldButton(ref pointsIn, "Add points", sBtn))
            {
                int v;
                if (int.TryParse(pointsIn, out v)) { G.SetSync(gd, "gameFranchisePoints", pts + v); status = "Franchise points +" + v; }
                else status = "Enter a whole number";
            }
            EndCard();

            GUI.enabled = true;
        }

        // ---------------- Player ----------------
        void PagePlayer()
        {
            bool havePlayer = LocalPlayerController() != null;
            if (!havePlayer)
            {
                BeginCard("No player yet");
                Muted("Load into a store. Settings below apply as soon as your player spawns.");
                EndCard();
            }

            BeginCard("Movement");
            speedMult = Slider("Walk / run speed", speedMult, 1f, 10f, "x{v}", 0.5f, 1f);
            jumpMult = Slider("Jump height", jumpMult, 1f, 10f, "x{v}", 0.5f, 1f);
            GUILayout.Space(2);
            Muted("Sprint is already unlimited: the game has no stamina.");
            EndCard();

            BeginCard("Fly / noclip");
            bool want = Switch("Fly through walls  <color=#8B91A1>(F9)</color>", noclip);
            if (want != noclip) SetNoclip(want);
            flySpeed = Slider("Fly speed", flySpeed, 2f, 60f, "{v}", 1f, 12f);
            GUILayout.Space(2);
            Muted("WASD move · Space up · Ctrl down · Shift 3x faster. Hide this window (F8) to look around.");
            EndCard();

            GUILayout.Space(4);
            Muted("Movement changes only affect you. Other players will see you move fast or fly.");
        }

        // ---------------- Tokens & cosmetics ----------------
        static readonly Color[] TokenColors = { Hex(0xFFD54F), Hex(0xB0BEC5), Hex(0x7CFC9A), Hex(0xFF8A80), Hex(0x81D4FA), Hex(0xFFE0B2), Hex(0xCE93D8) };

        void PageTokens()
        {
            var ach = G.Instance("AchievementsManager");
            if (ach == null)
            {
                BeginCard("Not ready");
                Muted("The achievements system hasn't loaded yet.");
                EndCard();
                return;
            }

            BeginCard("Event tokens");
            var arr = G.Get(ach, "evtsTkns") as int[];
            if (arr == null) Muted("Token data not loaded yet.");
            else
            {
                for (int i = 0; i < arr.Length; i++)
                {
                    GUILayout.BeginHorizontal();
                    var c = i < TokenColors.Length ? TokenColors[i] : cText;
                    GUILayout.Label("<color=#" + ColorUtility.ToHtmlStringRGB(c) + ">●</color>  " + (i < TokenNames.Length ? TokenNames[i] : "Token " + i), sLabel, GUILayout.Width(120));
                    GUILayout.Label(arr[i].ToString("N0"), sValue, GUILayout.Width(50));
                    GUILayout.FlexibleSpace();
                    if (GUILayout.Button("−1", sBtnSmall, GUILayout.Width(40))) ChangeToken(ach, arr, i, -1);
                    if (GUILayout.Button("+1", sBtnSmall, GUILayout.Width(40))) ChangeToken(ach, arr, i, 1);
                    if (GUILayout.Button("+10", sBtnSmall, GUILayout.Width(44))) ChangeToken(ach, arr, i, 10);
                    if (GUILayout.Button("+100", sBtnSmall, GUILayout.Width(50))) ChangeToken(ach, arr, i, 100);
                    GUILayout.EndHorizontal();
                }
                GUILayout.Space(4);
                Muted("Account-wide. Saved to your account file after every change.");
            }
            EndCard();

            var unl = G.Get(ach, "unlockedArray") as bool[];
            if (unl != null)
            {
                int have = 0;
                foreach (var b in unl) if (b) have++;
                BeginCard("Cosmetics");
                Row("Gachapon unlockables", have + " / " + unl.Length);
                Bar(unl.Length > 0 ? (float)have / unl.Length : 0f, have == unl.Length ? cGreen : cAccent);
                GUILayout.Space(6);
                GUI.enabled = have < unl.Length;
                if (GUILayout.Button(have < unl.Length ? "Unlock all cosmetics" : "Everything unlocked", sBtnAccent)) UnlockAllCosmetics(ach, unl);
                GUI.enabled = true;
                EndCard();
            }

            GUILayout.Space(4);
            Muted("Saving tokens or cosmetics runs the game's achievement check, which can unlock Steam achievements.");
        }

        // ---------------- Misc ----------------
        void PageMisc()
        {
            BeginCard("Session");
            Row("Role", G.IsHost ? "<color=#3DDC84>Host</color>" : "Client / menu");
            Row("Scene", UnityEngine.SceneManagement.SceneManager.GetActiveScene().name);
            Row("Player spawned", LocalPlayerController() != null ? "Yes" : "No");
            Row("Noclip", noclip ? "<color=#3DDC84>On</color>" : "Off");
            EndCard();

            BeginCard("Hotkeys");
            Row("Show / hide this window", "F8");
            Row("Toggle fly / noclip", "F9");
            EndCard();

            BeginCard("Log file");
            Muted(Log.FilePath ?? "(not available)");
            GUILayout.Space(4);
            if (GUILayout.Button("Open log folder", sBtn) && Log.FilePath != null)
                Application.OpenURL("file:///" + Path.GetDirectoryName(Log.FilePath).Replace('\\', '/'));
            EndCard();

            BeginCard("Helper");
            Muted("Unloading turns off noclip and resets speed and jump. To load the helper again, restart the game and run the injector.");
            GUILayout.Space(4);
            if (GUILayout.Button("Unload helper", sBtnDanger)) Loader.Unload();
            EndCard();
        }

        string loggedStatus = "";

        // ---------- Cosmetics ----------
        // Game's own unlock path is AchievementsManager.GetUnlockable(index, capsule): sets the flag and
        // repaints the unlockables UI. Calling it per item would pop one notification each, so set all
        // flags, then call it once on an already-unlocked index purely to refresh the UI, then save.
        void UnlockAllCosmetics(object ach, bool[] unl)
        {
            int n = 0;
            for (int i = 0; i < unl.Length; i++) if (!unl[i]) { unl[i] = true; n++; }
            try { G.Call(ach, "GetUnlockable", 0, null); }
            catch (Exception e) { Log.W("Cosmetics UI refresh skipped: " + (e.InnerException ?? e).Message); }
            try
            {
                G.Call(ach, "SavebufferValues");
                status = "Unlocked " + n + " cosmetics (saved)";
            }
            catch (Exception e) { status = "Unlocked " + n + " but save failed: " + (e.InnerException ?? e).Message; Log.W("Cosmetics save failed: " + (e.InnerException ?? e)); }
        }

        // ---------- Fly / noclip ----------
        // The local player is StarterAssets.FirstPersonController.Instance (moves via CharacterController).
        // Mouse look lives in CustomCameraController, so disabling the controller + collider keeps looking working.
        bool noclip;
        float flySpeed = 12f;
        Behaviour fpc;
        CharacterController cc;

        static Behaviour LocalPlayerController()
        {
            var t = Type.GetType("StarterAssets.FirstPersonController, Unity.StarterAssets");
            if (t == null) return null;
            var f = t.GetField("Instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            return f != null ? f.GetValue(null) as Behaviour : null;
        }

        void SetNoclip(bool on)
        {
            try
            {
                if (on)
                {
                    fpc = LocalPlayerController();
                    if (fpc == null) { status = "Noclip: player not found (load into a store)"; return; }
                    cc = fpc.GetComponent<CharacterController>();
                    fpc.enabled = false;
                    if (cc != null) cc.enabled = false;
                    noclip = true;
                    status = "Noclip ON";
                }
                else
                {
                    noclip = false;
                    if (cc != null) cc.enabled = true;
                    if (fpc != null)
                    {
                        G.SetSync(fpc, "_verticalVelocity", 0f);   // no stored fall speed when gravity returns
                        fpc.enabled = true;
                    }
                    status = "Noclip OFF";
                }
                Log.W(status);
            }
            catch (Exception e) { noclip = false; status = "Noclip error: " + e.Message; Log.W("Noclip failed: " + e); }
        }

        // ---------- Speed / jump multipliers ----------
        // FirstPersonController.Move picks CrouchSpeed / MoveSpeed / SprintSpeed and clamps _speed to SprintSpeed,
        // so all three are scaled. Originals are remembered per player object and restored at x1.
        float speedMult = 1f, jumpMult = 1f;
        float appliedSpeed = 1f, appliedJump = 1f;
        Behaviour multTarget;
        float baseMove, baseSprint, baseCrouch, baseJump;
        static readonly BindingFlags Inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        static float GetF(object o, string n) { return (float)o.GetType().GetField(n, Inst).GetValue(o); }
        static void SetF(object o, string n, float v) { o.GetType().GetField(n, Inst).SetValue(o, v); }

        void ApplyMovementMults()
        {
            var p = LocalPlayerController();
            if (p == null) { multTarget = null; return; }
            if (!ReferenceEquals(p, multTarget))
            {
                // New player object (new scene/store): its fields are the game's defaults.
                multTarget = p;
                baseMove = GetF(p, "MoveSpeed"); baseSprint = GetF(p, "SprintSpeed");
                baseCrouch = GetF(p, "CrouchSpeed"); baseJump = GetF(p, "JumpHeight");
                appliedSpeed = appliedJump = 1f;
                Log.W(string.Format("Player speeds: move={0} sprint={1} crouch={2} jump={3}", baseMove, baseSprint, baseCrouch, baseJump));
            }
            if (speedMult != appliedSpeed)
            {
                SetF(p, "MoveSpeed", baseMove * speedMult);
                SetF(p, "SprintSpeed", baseSprint * speedMult);
                SetF(p, "CrouchSpeed", baseCrouch * speedMult);
                appliedSpeed = speedMult;
                status = "Speed x" + speedMult.ToString("0.0");
            }
            if (jumpMult != appliedJump)
            {
                SetF(p, "JumpHeight", baseJump * jumpMult);
                appliedJump = jumpMult;
                status = "Jump x" + jumpMult.ToString("0.0");
            }
        }

        void FlyStep()
        {
            if (!noclip) return;
            if (fpc == null) { noclip = false; return; }   // player object destroyed (left store)
            var cam = Camera.main != null ? Camera.main.transform : fpc.transform;
            Vector3 dir = Vector3.zero;
            if (Input.GetKey(KeyCode.W)) dir += cam.forward;
            if (Input.GetKey(KeyCode.S)) dir -= cam.forward;
            if (Input.GetKey(KeyCode.D)) dir += cam.right;
            if (Input.GetKey(KeyCode.A)) dir -= cam.right;
            if (Input.GetKey(KeyCode.Space)) dir += Vector3.up;
            if (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.C)) dir -= Vector3.up;
            float speed = flySpeed * (Input.GetKey(KeyCode.LeftShift) ? 3f : 1f);
            if (dir.sqrMagnitude > 0f) fpc.transform.position += dir.normalized * speed * Time.unscaledDeltaTime;
        }

        // Index order verified from MisterGift.GetStarToken / AchievementsManager.RequestGachaponSphere.
        static readonly string[] TokenNames = { "Star", "Moon", "Alien", "Candy", "Snow", "Egg", "Sour candy" };
        static string TokenName(int i) { return i < TokenNames.Length ? TokenNames[i] + " tokens" : "Token " + i; }

        void ChangeToken(object ach, int[] arr, int index, int amount)
        {
            try
            {
                if (arr[index] + amount < 0) amount = -arr[index];
                if (amount == 0) return;
                G.Call(ach, "AddToken", index, amount);   // game's own: updates the token counter UI
                G.Call(ach, "SavebufferValues");          // game's own: writes buffervalues1.es3
                status = string.Format("{0} {1}{2} (now {3})", TokenName(index), amount > 0 ? "+" : "", amount, arr[index]);
            }
            catch (Exception e) { status = "Error: " + (e.InnerException ?? e).Message; Log.W("ChangeToken failed: " + (e.InnerException ?? e)); }
        }

        void AddMoney(object gd, float amount)
        {
            try
            {
                // The game's own command: clamps 0..2.14e9, rounds to cents, syncs, plays the sound.
                G.Call(gd, "CmdAlterFundsWithoutExperience", amount);
                status = string.Format("Money {0}{1:N2}", amount >= 0 ? "+" : "", amount);
            }
            catch (Exception e) { status = "Error: " + (e.InnerException ?? e).Message; Log.W("AddMoney failed: " + (e.InnerException ?? e)); }
        }
    }
}
