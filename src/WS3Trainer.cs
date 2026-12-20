using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace WS3Trainer
{
    /// <summary>
    /// WitchSpring3 Re:Fine 修改器（喵喵之泉·改进版）
    /// 直接绑定游戏 DataSet / BattleSystem，功能实时生效。
    /// v1.2：修复加速覆盖暂停、无限 SP 退出还原、无敌覆盖召唤玩偶队友及云存档说明。
    /// </summary>
    [BepInPlugin("ws3.trainer.enhanced", "WS3 Trainer Enhanced", "1.2.0")]
    public class TrainerPlugin : BaseUnityPlugin
    {
        public const string Version = "1.2.0";
        public static TrainerPlugin Inst;

        // ---- 运行期开关（供 Harmony 补丁读取）----
        public static bool GodMode;
        public static bool OneHit;
        public static bool InfMp;
        public static bool InfSp;
        public static bool SpeedOn;
        public static float SpeedVal = 2f;

        // ---- 配置 ----
        private ConfigEntry<bool> cGod, cOneHit, cInfMp, cInfSp, cSpeedOn;
        private ConfigEntry<float> cSpeedVal, cScale, cWinX, cWinY;
        private ConfigEntry<string> cHotkey;
        private ConfigEntry<int> cTab;

        // ---- UI 状态 ----
        private bool show;
        private KeyCode hotkey = KeyCode.F1;
        private float userScale = 1f;   // 用户设定的缩放
        private float s = 1f;           // 实际缩放 = 用户缩放 × 屏幕高度/1080
        private float builtScale = -1f;
        private int tab;
        private Rect winRect = new Rect(40f, 40f, 800f, 660f);
        private bool winPlaced;
        private float prevTimeScale = 1f;
        private bool timeScaleApplied;
        private long savedSp = -1L;
        private float lastPosSave;
        private Vector2 scroll;

        private static readonly string[] Tabs = new string[] { "常  用", "角色属性", "物  品", "战  斗", "设  置" };
        private static readonly KeyCode[] HotkeyChoices = new KeyCode[]
        {
            KeyCode.F1, KeyCode.F2, KeyCode.F3, KeyCode.F4,
            KeyCode.F5, KeyCode.F6, KeyCode.F7, KeyCode.F8
        };
        private static readonly float[] SpeedPresets = new float[] { 1.5f, 2f, 3f, 4f, 5f };

        // 输入缓冲
        private string bGold = "", bSoul = "", bMaxSoul = "", bStone = "", bDays = "";
        private string bHp = "", bMaxHp = "", bMp = "", bMaxMp = "", bStr = "", bDef = "", bAgt = "", bSp = "";
        private string bAtkLv = "", bDefLv = "", bMakeLv = "", bMagLv = "", bMagSwLv = "";
        private int statMember;
        private string itemSearch = "";
        private int itemPage;
        private List<ItemEntry> items;
        private bool itemsDirty = true;

        // 操作反馈（底部状态栏）
        private static string toast;
        private static bool toastWarn;
        private static float toastAt = -100f;

        private class ItemEntry
        {
            public string Id;
            public string Name;
        }

        // ================= 生命周期 =================
        private void Awake()
        {
            Inst = this;

            cGod = Config.Bind("战斗", "无敌模式", false, "关闭战斗伤害对主角的扣血");
            cOneHit = Config.Bind("战斗", "一击必杀", false, "对敌人造成的伤害提高到必定致死");
            cInfMp = Config.Bind("战斗", "无限MP", false, "每帧把 MP 回满");
            cInfSp = Config.Bind("战斗", "无限SP", false, "每帧把 SP 抬到 9999");
            cSpeedOn = Config.Bind("战斗", "加速开启", false, "启用游戏加速");
            cSpeedVal = Config.Bind("战斗", "加速倍率", 2f, "游戏速度倍率 1~5");
            cScale = Config.Bind("界面", "缩放", 1f, "界面缩放 0.7~2.0（以 1080p 为基准，会按屏幕高度自动换算）");
            cWinX = Config.Bind("界面", "窗口X", -1f, "窗口左上角 X（-1 = 自动居中）");
            cWinY = Config.Bind("界面", "窗口Y", -1f, "窗口左上角 Y（-1 = 自动居中）");
            cHotkey = Config.Bind("界面", "快捷键", "F1", "显示/隐藏修改器的按键");
            cTab = Config.Bind("界面", "页签", 0, "上次打开的页签");

            LoadFromConfig();

            try
            {
                Harmony h = new Harmony("ws3.trainer.enhanced");
                h.PatchAll(typeof(Patch_GetDamage));
                Logger.LogInfo("[WS3Trainer] Harmony 补丁已应用 (BattleInfo.GetDamage)");
            }
            catch (Exception e)
            {
                Logger.LogError("[WS3Trainer] Harmony 补丁失败: " + e);
            }

            Logger.LogInfo("[WS3Trainer] 已加载 喵喵之泉·改进版 v" + Version + "，按 " + hotkey + " 打开菜单");
        }

        private void LoadFromConfig()
        {
            GodMode = cGod.Value;
            OneHit = cOneHit.Value;
            InfMp = cInfMp.Value;
            InfSp = cInfSp.Value;
            SpeedOn = cSpeedOn.Value;
            SpeedVal = Mathf.Clamp(cSpeedVal.Value, 1f, 5f);
            userScale = Mathf.Clamp(cScale.Value, 0.7f, 2f);
            tab = Mathf.Clamp(cTab.Value, 0, Tabs.Length - 1);
            KeyCode k;
            if (Enum.TryParse<KeyCode>(cHotkey.Value, true, out k)) hotkey = k;
        }

        private void SaveUiPos()
        {
            cWinX.Value = Mathf.Round(winRect.x);
            cWinY.Value = Mathf.Round(winRect.y);
        }

        private void Update()
        {
            if (Input.GetKeyDown(hotkey)) show = !show;
            if (Input.GetKeyDown(KeyCode.F9)) RunSelfTest();

            // 窗口拖动后自动保存位置（限频）
            if (show && winPlaced && Time.realtimeSinceStartup - lastPosSave > 1.5f)
            {
                lastPosSave = Time.realtimeSinceStartup;
                if (Mathf.Abs(cWinX.Value - winRect.x) > 1f || Mathf.Abs(cWinY.Value - winRect.y) > 1f) SaveUiPos();
            }

            DataSet ds = DS;
            if (ds != null)
            {
                try
                {
                    if (InfMp && ds.mp.Count > 0 && ds.maxMp.Count > 0) ds.mp[0] = ds.maxMp[0];
                    if (InfSp && ds.sp.Count > 0)
                    {
                        if (savedSp < 0L && ds.sp[0] < 9999L) savedSp = ds.sp[0];
                        if (ds.sp[0] < 9999L) ds.sp[0] = 9999L;
                    }
                    else if (!InfSp && savedSp >= 0L && ds.sp.Count > 0)
                    {
                        if (ds.sp[0] == 9999L) ds.sp[0] = savedSp;
                        savedSp = -1L;
                    }

                    // 无敌兜底：万一走了非 GetDamage 路径（剧情伤害/脚本），保证我方阵营（含召唤玩偶）不会倒下
                    if (GodMode && ds.bs != null && ds.bs.battleInfo != null && ds.bs.battleInfo.Count > 0)
                    {
                        if (ds.hp.Count > 0 && ds.hp[0] <= 0L && ds.maxHp.Count > 0) ds.hp[0] = ds.maxHp[0];
                        for (int i = 0; i < ds.bs.battleInfo.Count; i++)
                        {
                            BattleInfo bi = ds.bs.battleInfo[i];
                            if (bi == null || bi.teamNum != 0 || bi.hp > 0L) continue;
                            long restoreHp = bi.maxHp > 0L ? bi.maxHp : (ds.maxHp.Count > 0 ? ds.maxHp[0] : 0L);
                            if (restoreHp > 0L) bi.hp = restoreHp;
                        }
                    }

                    // 战斗进入/退出日志（只打一次，方便验证补丁环境）
                    bool inBattle = InBattle(ds);
                    if (inBattle != wasInBattle)
                    {
                        wasInBattle = inBattle;
                        if (inBattle)
                        {
                            StringBuilder sb = new StringBuilder();
                            for (int i = 0; i < ds.bs.battleInfo.Count; i++)
                            {
                                BattleInfo bi2 = ds.bs.battleInfo[i];
                                if (bi2 == null) continue;
                                sb.Append("[").Append(i).Append("]")
                                  .Append(bi2.gameObject != null ? bi2.gameObject.name : "?")
                                  .Append(" team=").Append(bi2.teamNum)
                                  .Append(" hp=").Append(bi2.hp).Append("/").Append(bi2.maxHp).Append(" ");
                            }
                            Log("进入战斗: " + ds.bs.battleInfo.Count + " 单位  " + sb.ToString()
                                + " ｜ 无敌=" + GodMode + " 一击=" + OneHit);
                        }
                        else Log("离开战斗");
                    }
                }
                catch (Exception) { }
            }

            if (SpeedOn)
            {
                // 仅在游戏非暂停状态（timeScale > 0.01）下加速，避免强行解冻暂停/过场
                if (Time.timeScale > 0.01f)
                {
                    if (!timeScaleApplied)
                    {
                        prevTimeScale = 1f;
                        timeScaleApplied = true;
                    }
                    float target = Mathf.Clamp(SpeedVal, 1f, 5f);
                    if (Mathf.Abs(Time.timeScale - target) > 0.01f) Time.timeScale = target;
                }
            }
            else if (timeScaleApplied)
            {
                if (Time.timeScale > 0.01f) Time.timeScale = prevTimeScale <= 0.01f ? 1f : prevTimeScale;
                timeScaleApplied = false;
            }
        }

        private void OnDestroy()
        {
            if (timeScaleApplied) Time.timeScale = prevTimeScale <= 0f ? 1f : prevTimeScale;
        }

        /// <summary>F9 只读诊断：把当前数值写进 BepInEx 日志。</summary>
        private void RunSelfTest()
        {
            DataSet ds = DS;
            if (ds == null) { Log("诊断: DataSet 为空"); Toast("诊断：未连接到游戏数据", true); return; }
            try
            {
                long getStr = -1, getDef = -1, getSp = -1, getAgt = -1;
                try { getStr = ds.GetSTR(); } catch (Exception) { }
                try { getDef = ds.GetDef(); } catch (Exception) { }
                try { getSp = ds.GetSP(); } catch (Exception) { }
                try { getAgt = ds.GetAgt(0); } catch (Exception) { }

                Log("诊断: gold=" + ds.gold + " soul=" + ds.soul + "/" + ds.maxSoul
                    + " days=" + ds.days + " 场景=" + SafeScene(ds)
                    + " members=" + (ds.memberNames == null ? 0 : ds.memberNames.Count)
                    + " hp=" + (ds.hp != null && ds.hp.Count > 0 ? ds.hp[0].ToString() : "-")
                    + "/" + (ds.maxHp != null && ds.maxHp.Count > 0 ? ds.maxHp[0].ToString() : "-")
                    + " mp=" + (ds.mp != null && ds.mp.Count > 0 ? ds.mp[0].ToString() : "-")
                    + "/" + (ds.maxMp != null && ds.maxMp.Count > 0 ? ds.maxMp[0].ToString() : "-"));
                Log("诊断(实际值): GetSTR=" + getStr + " GetDEF=" + getDef + " GetSP=" + getSp + " GetAGT=" + getAgt
                    + " 暴击等级=" + ds.attackLevel + " 防御等级=" + ds.defenceLevel
                    + " 战斗=" + (InBattle(ds) ? "是" : "否"));
                Toast("诊断信息已写入 BepInEx\\LogOutput.log", false);
            }
            catch (Exception e) { Log("诊断异常: " + e); }
        }

        // ================= 数据访问 =================
        private static DataSet DS
        {
            get
            {
                try { return MonoBehaviourSingleton<DataSet>.instance; }
                catch (Exception) { return null; }
            }
        }

        private static bool InGame(DataSet ds)
        {
            return ds != null && ds.hp != null && ds.hp.Count > 0;
        }

        private static bool InBattle(DataSet ds)
        {
            return ds != null && ds.bs != null && ds.bs.battleInfo != null && ds.bs.battleInfo.Count > 0;
        }

        private static long ParseLong(string str, long def)
        {
            long v;
            if (str != null && long.TryParse(str.Trim().Replace(",", ""), out v)) return v;
            return def;
        }

        private static bool TryParseFloat(string str, out float f)
        {
            f = 0f;
            if (str == null) return false;
            return float.TryParse(str.Trim().Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out f);
        }

        private static int ClampInt(long v)
        {
            if (v < 0L) return 0;
            if (v > 2000000000L) return 2000000000;
            return (int)v;
        }

        private static string N(long v)
        {
            return v.ToString("N0", CultureInfo.InvariantCulture);
        }

        private static void Toast(string msg, bool warn)
        {
            toast = msg;
            toastWarn = warn;
            toastAt = Time.realtimeSinceStartup;
        }

        private static string SafeScene(DataSet ds)
        {
            try { return ds.GetNowSceneName(); } catch (Exception) { return "?"; }
        }

        private static void SetAll(List<long> list, long v)
        {
            if (list == null) return;
            for (int i = 0; i < list.Count; i++) list[i] = v;
        }

        private static void SetIdx(List<long> list, int idx, long v)
        {
            if (list != null && idx < list.Count) list[idx] = v;
        }

        /// <summary>
        /// 让游戏的 HUD 立即反映改动（HP/MP/灵魂/运动次数/金币文本）。
        /// 游戏只在特定事件里刷新这些 UI，直接写字段会显示旧值。
        /// </summary>
        public static void RefreshHud(DataSet ds)
        {
            if (ds == null) return;
            try
            {
                PlayController pc = UnityEngine.Object.FindObjectOfType<PlayController>();
                if (pc != null)
                {
                    try { pc.SetHpBar(); } catch (Exception) { }
                }

                UnityEngine.UI.Text[] texts = UnityEngine.Object.FindObjectsOfType<UnityEngine.UI.Text>();
                for (int i = 0; i < texts.Length; i++)
                {
                    UnityEngine.UI.Text t = texts[i];
                    if (t == null) continue;
                    string nm = t.gameObject.name;
                    if (nm == "hpText")
                    {
                        if (ds.hp.Count > 0 && ds.maxHp.Count > 0) t.text = ds.hp[0] + "/" + ds.maxHp[0];
                    }
                    else if (nm == "mpText")
                    {
                        if (ds.mp.Count > 0 && ds.maxMp.Count > 0) t.text = ds.mp[0] + "/" + ds.maxMp[0];
                    }
                    else if (nm == "soulText") t.text = ds.soul.ToString() + "/" + ds.maxSoul.ToString();
                    else if (nm == "sportText") t.text = ds.sportTimes.ToString();
                    else if (nm.ToLowerInvariant().Contains("gold")) t.text = ds.gold.ToString();
                }
            }
            catch (Exception e) { Log("RefreshHud: " + e.Message); }
        }

        private static void Log(string msg)
        {
            if (Inst != null) Inst.Logger.LogInfo("[WS3Trainer] " + msg);
        }

        private static int dmgLogCount;
        private static bool wasInBattle;

        /// <summary>战斗补丁命中日志（限流，只记前几次，便于确认补丁真的执行了）。</summary>
        public static void LogDamagePatch(string tag, BattleInfo bi, long power)
        {
            if (dmgLogCount >= 10) return;
            dmgLogCount++;
            string nm = (bi != null && bi.gameObject != null) ? bi.gameObject.name : "?";
            Log("伤害补丁[" + tag + "] " + nm + " team=" + (bi != null ? bi.teamNum : -1)
                + " myNum=" + (bi != null ? bi.myNum : -1)
                + " hp=" + (bi != null ? bi.hp : -1) + " power=" + power);
        }

        private static void SyncBattleBars(DataSet ds)
        {
            try
            {
                if (!InBattle(ds)) return;
                BattleInfo bi = ds.bs.battleInfo[0];
                if (bi == null) return;
                bi.hp = ds.hp[0];
                bi.mp = ds.mp[0];
                bi.maxHp = ds.maxHp[0];
                bi.maxMp = ds.maxMp[0];
                ds.bs.SetHpBar(0);
                ds.bs.SetPlayerMpBar();
            }
            catch (Exception) { }
        }

        // =====================================================================
        //                                界  面
        // =====================================================================

        // ---- 配色 ----
        private static readonly Color CText = new Color(0.93f, 0.94f, 0.96f, 1f);
        private static readonly Color CDim = new Color(0.60f, 0.64f, 0.70f, 1f);
        private static readonly Color CFaint = new Color(0.42f, 0.45f, 0.51f, 1f);
        private static readonly Color CAccent = new Color(0.96f, 0.74f, 0.32f, 1f);
        private static readonly Color CDark = new Color(0.09f, 0.07f, 0.04f, 1f);
        private static readonly Color COk = new Color(0.40f, 0.85f, 0.56f, 1f);
        private static readonly Color CWarn = new Color(1.00f, 0.55f, 0.45f, 1f);

        private Texture2D tBg, tTitle, tSide, tCard, tLine, tAccent, tNavOn, tNavHover;
        private Texture2D tBtn, tBtnHover, tBtnActive, tPri, tPriHover, tPriActive;
        private Texture2D tField, tFieldFocus, tOn, tOnHover, tOff, tOffHover, tRowAlt;
        private Texture2D tBarBack, tBarHp, tBarEnemy, tBarMp, tScrollBg, tScrollThumb;

        private Font uiFont;
        private GUISkin skin;
        private GUIStyle sTitle, sTitleRight, sClose, sStatus, sNav, sNavOn, sCard, sCardTitle, sCardSub;
        private GUIStyle sLabel, sDim, sValue, sHint, sColHead, sBtn, sPri, sField, sPlaceholder;
        private GUIStyle sSwOn, sSwOff, sChip, sChipOn, sRow, sRowAlt, sBarText, sFooter, sFooterOk, sFooterWarn;
        private GUIStyle sTagAlly, sTagEnemy, sItemName, sItemId, sItemCount;

        private float RowH { get { return 32f * s; } }

        private static Texture2D MakeTex(Color c)
        {
            Texture2D t = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            t.SetPixel(0, 0, c);
            t.Apply();
            t.hideFlags = HideFlags.HideAndDontSave;
            return t;
        }

        /// <summary>带 1px 边框的贴图（配合 style.border = 1 使用）。</summary>
        private static Texture2D MakeFramed(Color fill, Color edge)
        {
            Texture2D t = new Texture2D(4, 4, TextureFormat.RGBA32, false);
            for (int y = 0; y < 4; y++)
                for (int x = 0; x < 4; x++)
                    t.SetPixel(x, y, (x == 0 || y == 0 || x == 3 || y == 3) ? edge : fill);
            t.filterMode = FilterMode.Point;
            t.wrapMode = TextureWrapMode.Clamp;
            t.Apply();
            t.hideFlags = HideFlags.HideAndDontSave;
            return t;
        }

        private static Color Rgb(float r, float g, float b)
        {
            return new Color(r, g, b, 1f);
        }

        private void BuildTextures()
        {
            if (tBg != null) return;
            Color edge = Rgb(0.21f, 0.24f, 0.30f);
            tBg = MakeTex(Rgb(0.078f, 0.088f, 0.112f));
            tTitle = MakeTex(Rgb(0.105f, 0.118f, 0.150f));
            tSide = MakeTex(Rgb(0.060f, 0.068f, 0.088f));
            tCard = MakeFramed(Rgb(0.118f, 0.132f, 0.168f), Rgb(0.165f, 0.185f, 0.230f));
            tLine = MakeTex(edge);
            tAccent = MakeTex(CAccent);
            tNavOn = MakeTex(Rgb(0.200f, 0.170f, 0.115f));
            tNavHover = MakeTex(Rgb(0.120f, 0.135f, 0.170f));
            tBtn = MakeFramed(Rgb(0.195f, 0.220f, 0.280f), Rgb(0.255f, 0.285f, 0.355f));
            tBtnHover = MakeFramed(Rgb(0.265f, 0.300f, 0.380f), Rgb(0.340f, 0.380f, 0.470f));
            tBtnActive = MakeFramed(Rgb(0.145f, 0.165f, 0.210f), Rgb(0.255f, 0.285f, 0.355f));
            tPri = MakeFramed(Rgb(0.860f, 0.640f, 0.260f), Rgb(0.960f, 0.760f, 0.360f));
            tPriHover = MakeFramed(Rgb(0.960f, 0.740f, 0.340f), Rgb(1.000f, 0.840f, 0.480f));
            tPriActive = MakeFramed(Rgb(0.720f, 0.520f, 0.200f), Rgb(0.860f, 0.640f, 0.260f));
            tField = MakeFramed(Rgb(0.050f, 0.058f, 0.076f), Rgb(0.230f, 0.260f, 0.330f));
            tFieldFocus = MakeFramed(Rgb(0.060f, 0.068f, 0.090f), CAccent);
            tOn = MakeFramed(Rgb(0.180f, 0.560f, 0.360f), Rgb(0.300f, 0.720f, 0.480f));
            tOnHover = MakeFramed(Rgb(0.220f, 0.640f, 0.420f), Rgb(0.360f, 0.800f, 0.540f));
            tOff = MakeFramed(Rgb(0.200f, 0.215f, 0.255f), Rgb(0.270f, 0.290f, 0.340f));
            tOffHover = MakeFramed(Rgb(0.260f, 0.280f, 0.330f), Rgb(0.340f, 0.360f, 0.420f));
            tRowAlt = MakeTex(Rgb(0.140f, 0.156f, 0.196f));
            tBarBack = MakeTex(Rgb(0.050f, 0.056f, 0.072f));
            tBarHp = MakeTex(Rgb(0.250f, 0.700f, 0.450f));
            tBarEnemy = MakeTex(Rgb(0.820f, 0.320f, 0.300f));
            tBarMp = MakeTex(Rgb(0.300f, 0.520f, 0.900f));
            tScrollBg = MakeTex(Rgb(0.070f, 0.078f, 0.100f));
            tScrollThumb = MakeTex(Rgb(0.300f, 0.335f, 0.410f));
        }

        private GUIStyle Txt(int size, Color c, TextAnchor a, bool bold)
        {
            GUIStyle st = new GUIStyle();
            st.font = uiFont;
            st.fontSize = size;
            st.normal.textColor = c;
            st.alignment = a;
            st.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
            st.clipping = TextClipping.Clip;
            st.richText = true;
            return st;
        }

        private GUIStyle Btn(Texture2D n, Texture2D h, Texture2D a, Color txt, int size)
        {
            GUIStyle st = Txt(size, txt, TextAnchor.MiddleCenter, false);
            st.normal.background = n;
            st.hover.background = h; st.hover.textColor = txt;
            st.active.background = a; st.active.textColor = txt;
            st.focused.background = n; st.focused.textColor = txt;
            st.border = new RectOffset(1, 1, 1, 1);
            st.padding = new RectOffset(Px(8), Px(8), Px(3), Px(3));
            st.margin = new RectOffset(Px(3), Px(3), Px(2), Px(2));
            return st;
        }

        private int Px(float v)
        {
            return Mathf.Max(1, Mathf.RoundToInt(v * s));
        }

        private void EnsureStyles()
        {
            if (uiFont == null)
            {
                // 西文/数字 Times New Roman，中文自动回落到仿宋
                try
                {
                    uiFont = Font.CreateDynamicFontFromOSFont(
                        new string[] { "Times New Roman", "FangSong", "仿宋", "STFangsong" }, 18);
                }
                catch (Exception) { uiFont = null; }
                if (uiFont == null) uiFont = Resources.GetBuiltinResource<Font>("Arial.ttf");
                builtScale = -1f;
            }
            if (Mathf.Abs(builtScale - s) < 0.001f && skin != null) return;
            builtScale = s;
            BuildTextures();

            int fs = Mathf.RoundToInt(17f * s);
            int fsS = Mathf.RoundToInt(15f * s);
            int fsXs = Mathf.RoundToInt(14f * s);

            if (skin == null) skin = UnityEngine.Object.Instantiate(GUI.skin);
            skin.font = uiFont;
            skin.verticalScrollbar = new GUIStyle();
            skin.verticalScrollbar.normal.background = tScrollBg;
            skin.verticalScrollbar.fixedWidth = 10f * s;
            skin.verticalScrollbar.margin = new RectOffset(Px(6), 0, 0, 0);
            skin.verticalScrollbarThumb = new GUIStyle();
            skin.verticalScrollbarThumb.normal.background = tScrollThumb;
            skin.verticalScrollbarThumb.fixedWidth = 10f * s;
            skin.verticalScrollbarThumb.fixedHeight = 0f;
            skin.verticalScrollbarUpButton = new GUIStyle();
            skin.verticalScrollbarDownButton = new GUIStyle();
            skin.horizontalScrollbar = new GUIStyle();
            skin.horizontalScrollbarThumb = new GUIStyle();
            skin.horizontalScrollbarLeftButton = new GUIStyle();
            skin.horizontalScrollbarRightButton = new GUIStyle();
            skin.settings.cursorColor = CAccent;
            skin.settings.selectionColor = new Color(0.96f, 0.74f, 0.32f, 0.35f);

            sTitle = Txt(Mathf.RoundToInt(19f * s), CText, TextAnchor.MiddleLeft, true);
            sTitleRight = Txt(fsXs, CDim, TextAnchor.MiddleRight, false);
            sClose = Btn(tTitle, MakeTex(Rgb(0.75f, 0.25f, 0.25f)), MakeTex(Rgb(0.55f, 0.18f, 0.18f)), CText, Mathf.RoundToInt(22f * s));
            sClose.border = new RectOffset(0, 0, 0, 0);
            sClose.margin = new RectOffset(0, 0, 0, 0);
            sStatus = Txt(fsS, CDim, TextAnchor.MiddleLeft, false);

            sNav = Txt(fs, CDim, TextAnchor.MiddleLeft, false);
            sNav.padding = new RectOffset(Px(16), Px(6), 0, 0);
            sNav.hover.background = tNavHover; sNav.hover.textColor = CText;
            sNavOn = Txt(fs, CAccent, TextAnchor.MiddleLeft, true);
            sNavOn.padding = new RectOffset(Px(16), Px(6), 0, 0);

            sCard = new GUIStyle();
            sCard.normal.background = tCard;
            sCard.border = new RectOffset(1, 1, 1, 1);
            sCard.padding = new RectOffset(Px(14), Px(14), Px(10), Px(12));
            sCard.margin = new RectOffset(0, Px(4), 0, Px(12));
            sCardTitle = Txt(fs, CAccent, TextAnchor.MiddleLeft, true);
            sCardTitle.fixedHeight = 26f * s;
            sCardSub = Txt(fsXs, CFaint, TextAnchor.MiddleRight, false);
            sCardSub.fixedHeight = 26f * s;

            sLabel = Txt(fs, CText, TextAnchor.MiddleLeft, false);
            sDim = Txt(fsS, CDim, TextAnchor.MiddleLeft, false);
            sValue = Txt(fs, Rgb(1f, 0.96f, 0.86f), TextAnchor.MiddleLeft, true);
            sHint = Txt(fsXs, CDim, TextAnchor.UpperLeft, false);
            sHint.wordWrap = true;
            sHint.clipping = TextClipping.Overflow;
            sHint.padding = new RectOffset(0, 0, Px(4), Px(2));
            sColHead = Txt(fsXs, CFaint, TextAnchor.MiddleLeft, false);

            sBtn = Btn(tBtn, tBtnHover, tBtnActive, CText, fsS);
            sPri = Btn(tPri, tPriHover, tPriActive, CDark, fsS);
            sPri.fontStyle = FontStyle.Bold;

            sField = Txt(fs, Color.white, TextAnchor.MiddleLeft, false);
            sField.normal.background = tField;
            sField.hover.background = tField; sField.hover.textColor = Color.white;
            sField.focused.background = tFieldFocus; sField.focused.textColor = Color.white;
            sField.active.background = tFieldFocus; sField.active.textColor = Color.white;
            sField.border = new RectOffset(1, 1, 1, 1);
            sField.padding = new RectOffset(Px(8), Px(8), Px(3), Px(3));
            sField.margin = new RectOffset(Px(3), Px(3), Px(2), Px(2));
            sField.richText = false;
            sPlaceholder = Txt(fsXs, CFaint, TextAnchor.MiddleLeft, false);
            sPlaceholder.padding = new RectOffset(Px(10), Px(8), 0, 0);

            sSwOn = Btn(tOn, tOnHover, tOn, Color.white, fsS);
            sSwOn.fontStyle = FontStyle.Bold;
            sSwOff = Btn(tOff, tOffHover, tOff, CDim, fsS);
            sChip = Btn(tBtn, tBtnHover, tBtnActive, CText, fsS);
            sChipOn = Btn(tPri, tPri, tPri, CDark, fsS);
            sChipOn.fontStyle = FontStyle.Bold;

            sRow = new GUIStyle();
            sRow.padding = new RectOffset(Px(6), Px(6), Px(1), Px(1));
            sRowAlt = new GUIStyle(sRow);
            sRowAlt.normal.background = tRowAlt;

            sBarText = Txt(fsXs, Color.white, TextAnchor.MiddleCenter, false);
            sFooter = Txt(fsXs, CFaint, TextAnchor.MiddleLeft, false);
            sFooterOk = Txt(fsS, COk, TextAnchor.MiddleLeft, true);
            sFooterWarn = Txt(fsS, CWarn, TextAnchor.MiddleLeft, true);

            sTagAlly = Txt(fsXs, COk, TextAnchor.MiddleLeft, true);
            sTagEnemy = Txt(fsXs, CWarn, TextAnchor.MiddleLeft, true);
            sItemName = Txt(fs, CText, TextAnchor.MiddleLeft, false);
            sItemId = Txt(fsXs, CFaint, TextAnchor.MiddleLeft, false);
            sItemCount = Txt(fs, Rgb(1f, 0.96f, 0.86f), TextAnchor.MiddleRight, true);
            sItemCount.padding = new RectOffset(0, Px(10), 0, 0);
        }

        private void OnGUI()
        {
            if (!show) return;

            s = Mathf.Clamp(userScale * Screen.height / 1080f, 0.6f, 3f);
            EnsureStyles();

            GUISkin oldSkin = GUI.skin;
            GUI.skin = skin;

            float w = Mathf.Min(800f * s, Screen.width - 8f);
            float h = Mathf.Min(680f * s, Screen.height - 8f);
            winRect.width = w;
            winRect.height = h;

            if (!winPlaced)
            {
                winPlaced = true;
                if (cWinX.Value < 0f || cWinY.Value < 0f)
                {
                    winRect.x = (Screen.width - w) * 0.5f;
                    winRect.y = (Screen.height - h) * 0.5f;
                }
                else
                {
                    winRect.x = cWinX.Value;
                    winRect.y = cWinY.Value;
                }
            }
            winRect.x = Mathf.Clamp(winRect.x, -w + 120f * s, Screen.width - 120f * s);
            winRect.y = Mathf.Clamp(winRect.y, 0f, Screen.height - 40f * s);

            winRect = GUI.Window(0x5753, winRect, WindowFunc, "", GUIStyle.none);

            GUI.skin = oldSkin;
        }

        private void WindowFunc(int id)
        {
            float W = winRect.width, H = winRect.height;
            float th = 44f * s, sh = 32f * s, fh = 32f * s, side = 140f * s;

            if (Event.current.type == EventType.Repaint)
            {
                GUI.DrawTexture(new Rect(0f, 0f, W, H), tBg);
                GUI.DrawTexture(new Rect(0f, 0f, W, th), tTitle);
                GUI.DrawTexture(new Rect(0f, th - 2f * s, W, 2f * s), tAccent);
                GUI.DrawTexture(new Rect(0f, th, W, sh), tSide);
                GUI.DrawTexture(new Rect(0f, th + sh - 1f, W, 1f), tLine);
                GUI.DrawTexture(new Rect(0f, th + sh, side, H - th - sh - fh), tSide);
                GUI.DrawTexture(new Rect(side - 1f, th + sh, 1f, H - th - sh - fh), tLine);
                GUI.DrawTexture(new Rect(0f, H - fh, W, fh), tTitle);
                GUI.DrawTexture(new Rect(0f, H - fh, W, 1f), tLine);
                // 外框
                GUI.DrawTexture(new Rect(0f, 0f, W, 1f), tLine);
                GUI.DrawTexture(new Rect(0f, H - 1f, W, 1f), tLine);
                GUI.DrawTexture(new Rect(0f, 0f, 1f, H), tLine);
                GUI.DrawTexture(new Rect(W - 1f, 0f, 1f, H), tLine);
            }

            // ---- 标题栏 ----
            GUI.Label(new Rect(16f * s, 0f, W - 300f * s, th - 2f * s), "喵喵之泉 · 魔女之泉3 修改器", sTitle);
            GUI.Label(new Rect(W - 300f * s, 0f, 240f * s, th - 2f * s),
                "v" + Version + "　　按 " + hotkey + " 显示/隐藏", sTitleRight);
            if (GUI.Button(new Rect(W - th, 0f, th, th - 2f * s), "×", sClose)) show = false;

            // ---- 状态栏 ----
            DataSet ds = DS;
            GUI.Label(new Rect(16f * s, th, W - 32f * s, sh), StatusText(ds), sStatus);

            // ---- 侧边导航 ----
            float ny = th + sh + 12f * s;
            for (int i = 0; i < Tabs.Length; i++)
            {
                Rect r = new Rect(0f, ny + i * 46f * s, side - 1f, 40f * s);
                bool on = (i == tab);
                if (on && Event.current.type == EventType.Repaint)
                {
                    GUI.DrawTexture(r, tNavOn);
                    GUI.DrawTexture(new Rect(r.x, r.y, 4f * s, r.height), tAccent);
                }
                if (GUI.Button(r, Tabs[i], on ? sNavOn : sNav) && !on)
                {
                    tab = i;
                    scroll = Vector2.zero;
                    cTab.Value = i;
                    GUI.FocusControl(null);
                }
            }

            // ---- 内容区 ----
            Rect cr = new Rect(side + 14f * s, th + sh + 12f * s, W - side - 22f * s, H - th - sh - fh - 18f * s);
            GUILayout.BeginArea(cr);
            scroll = GUILayout.BeginScrollView(scroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar);
            try
            {
                switch (tab)
                {
                    case 0: TabCommon(ds); break;
                    case 1: TabStats(ds); break;
                    case 2: TabItems(ds); break;
                    case 3: TabBattle(ds); break;
                    default: TabSettings(); break;
                }
            }
            catch (Exception e)
            {
                GUILayout.Label("界面异常：" + e.Message, sHint);
            }
            GUILayout.EndScrollView();
            GUILayout.EndArea();

            // ---- 底部反馈栏 ----
            Rect fr = new Rect(16f * s, H - fh, W - 32f * s, fh);
            if (toast != null && Time.realtimeSinceStartup - toastAt < 4f)
                GUI.Label(fr, (toastWarn ? "※ " : "√ ") + toast, toastWarn ? sFooterWarn : sFooterOk);
            else
                GUI.Label(fr, "改动即时生效，需在游戏内存档才会永久保存　｜　F9 写诊断日志　｜　拖动标题栏移动窗口", sFooter);

            GUI.DragWindow(new Rect(0f, 0f, W - th, th));
        }

        private string StatusText(DataSet ds)
        {
            if (ds == null)
                return "<color=#FF8C73>●</color>  未连接游戏数据（请等待游戏加载完成）";
            if (!InGame(ds))
                return "<color=#F5BD52>●</color>  已连接　｜　当前在标题画面，进入游戏/读档后可修改角色　｜　场景 " + SafeScene(ds);
            string t = "<color=#66D98F>●</color>  已连接　｜　场景 <color=#EEF0F5>" + SafeScene(ds)
                + "</color>　｜　金钱 <color=#EEF0F5>" + N(ds.gold)
                + "</color>　｜　天数 <color=#EEF0F5>" + ds.days + "</color>";
            if (InBattle(ds)) t += "　｜　<color=#FF8C73>◆ 战斗中</color>";
            return t;
        }

        // ---------------- 通用控件 ----------------
        private void BeginCard(string title, string sub)
        {
            GUILayout.BeginVertical(sCard);
            GUILayout.BeginHorizontal();
            GUILayout.Label(title, sCardTitle);
            GUILayout.FlexibleSpace();
            if (!string.IsNullOrEmpty(sub)) GUILayout.Label(sub, sCardSub);
            GUILayout.EndHorizontal();
            GUILayout.Space(6f * s);
        }

        private void EndCard()
        {
            GUILayout.EndVertical();
        }

        private void Hint(string text)
        {
            GUILayout.Label(text, sHint);
        }

        private void Gap(float px)
        {
            GUILayout.Space(px * s);
        }

        private void Lbl(string text, GUIStyle st, float w)
        {
            GUILayout.Label(text, st, GUILayout.Width(w * s), GUILayout.Height(RowH));
        }

        private bool B(string text, float w)
        {
            return GUILayout.Button(text, sBtn, GUILayout.Width(w * s), GUILayout.Height(RowH));
        }

        private bool P(string text, float w)
        {
            return GUILayout.Button(text, sPri, GUILayout.Width(w * s), GUILayout.Height(RowH));
        }

        private bool BigBtn(string text)
        {
            return GUILayout.Button(text, sBtn, GUILayout.Height(38f * s), GUILayout.MinWidth(60f * s));
        }

        /// <summary>数字输入框（带占位提示，只接受数字/小数点/负号）。</summary>
        private string Field(string buf, float w, string placeholder)
        {
            string r = GUILayout.TextField(buf ?? "", 14, sField, GUILayout.Width(w * s), GUILayout.Height(RowH));
            if (r.Length > 0)
            {
                StringBuilder sb = new StringBuilder(r.Length);
                for (int i = 0; i < r.Length; i++)
                {
                    char c = r[i];
                    if ((c >= '0' && c <= '9') || c == '.' || c == '-') sb.Append(c);
                }
                r = sb.ToString();
            }
            if (r.Length == 0 && Event.current.type == EventType.Repaint)
                GUI.Label(GUILayoutUtility.GetLastRect(), placeholder, sPlaceholder);
            return r;
        }

        /// <summary>文本输入框（搜索用）。</summary>
        private string TextBox(string buf, float w, string placeholder)
        {
            string r = GUILayout.TextField(buf ?? "", 40, sField, GUILayout.Width(w * s), GUILayout.Height(RowH));
            if (r.Length == 0 && Event.current.type == EventType.Repaint)
                GUI.Label(GUILayoutUtility.GetLastRect(), placeholder, sPlaceholder);
            return r;
        }

        /// <summary>开关行：左侧名称+说明，右侧开关按钮；整行可点。</summary>
        private bool SwitchRow(string title, string desc, bool v)
        {
            GUILayout.BeginHorizontal(sRow);
            GUILayout.BeginVertical();
            GUILayout.Label(title, sLabel, GUILayout.Height(26f * s));
            GUILayout.Label(desc, sDim, GUILayout.Height(20f * s));
            GUILayout.EndVertical();
            GUILayout.FlexibleSpace();
            GUILayout.BeginVertical(GUILayout.Width(96f * s));
            GUILayout.Space(8f * s);
            bool clicked = GUILayout.Button(v ? "● 已开启" : "○ 已关闭", v ? sSwOn : sSwOff,
                GUILayout.Width(92f * s), GUILayout.Height(30f * s));
            GUILayout.EndVertical();
            GUILayout.EndHorizontal();
            Rect rr = GUILayoutUtility.GetLastRect();
            Event e = Event.current;
            if (!clicked && e.type == EventType.MouseDown && e.button == 0 && rr.Contains(e.mousePosition))
            {
                clicked = true;
                e.Use();
            }
            if (Event.current.type == EventType.Repaint)
                GUI.DrawTexture(new Rect(rr.x, rr.yMax + 3f * s, rr.width, 1f), tLine);
            GUILayout.Space(7f * s);
            return clicked ? !v : v;
        }

        private void Bar(float frac, Texture2D fill, string text, float w)
        {
            Rect r = GUILayoutUtility.GetRect(w * s, 22f * s, GUILayout.Width(w * s), GUILayout.Height(22f * s));
            r.y += 5f * s;
            if (Event.current.type == EventType.Repaint)
            {
                GUI.DrawTexture(r, tBarBack);
                GUI.DrawTexture(new Rect(r.x, r.y, r.width * Mathf.Clamp01(frac), r.height), fill);
            }
            GUI.Label(r, text, sBarText);
        }

        // ---------------- 常用 ----------------
        private void TabCommon(DataSet ds)
        {
            if (ds == null)
            {
                BeginCard("未连接", null);
                Hint("还没读到游戏数据。请等游戏加载到标题画面，再进入游戏或读取存档。");
                EndCard();
                return;
            }

            BeginCard("资源", "左侧为当前值，输入新值后点「设定」");

            GUILayout.BeginHorizontal();
            Lbl("金钱", sLabel, 92f); Lbl(N(ds.gold), sValue, 120f);
            bGold = Field(bGold, 110f, "新数值");
            if (P("设定", 56f))
            {
                ds.gold = ClampInt(ParseLong(bGold, ds.gold)); bGold = "";
                RefreshHud(ds); Toast("金钱已设为 " + N(ds.gold), false);
            }
            if (B("+1万", 62f)) { ds.gold = ClampInt(ds.gold + 10000L); RefreshHud(ds); Toast("金钱 +10,000 → " + N(ds.gold), false); }
            if (B("+100万", 74f)) { ds.gold = ClampInt(ds.gold + 1000000L); RefreshHud(ds); Toast("金钱 +1,000,000 → " + N(ds.gold), false); }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            Lbl("灵魂", sLabel, 92f); Lbl(ds.soul.ToString("F0") + " / " + ds.maxSoul.ToString("F0"), sValue, 120f);
            bSoul = Field(bSoul, 110f, "新数值");
            if (P("设定", 56f))
            {
                float f;
                if (TryParseFloat(bSoul, out f)) { ds.soul = f; bSoul = ""; RefreshHud(ds); Toast("灵魂已设为 " + f.ToString("F0"), false); }
                else Toast("请输入有效数字", true);
            }
            if (B("回满", 62f)) { ds.soul = ds.maxSoul; RefreshHud(ds); Toast("灵魂已回满", false); }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            Lbl("灵魂上限", sLabel, 92f); Lbl(ds.maxSoul.ToString("F0"), sValue, 120f);
            bMaxSoul = Field(bMaxSoul, 110f, "新数值");
            if (P("设定", 56f))
            {
                float f;
                if (TryParseFloat(bMaxSoul, out f)) { ds.maxSoul = f; ds.soul = f; bMaxSoul = ""; RefreshHud(ds); Toast("灵魂上限已设为 " + f.ToString("F0") + "（并回满）", false); }
                else Toast("请输入有效数字", true);
            }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            Lbl("灵魂石等级", sLabel, 92f); Lbl(ds.soulStoneLevel + "　(0~3)", sValue, 120f);
            bStone = Field(bStone, 110f, "0 ~ 3");
            if (P("设定", 56f))
            {
                ds.soulStoneLevel = Mathf.Clamp(ClampInt(ParseLong(bStone, ds.soulStoneLevel)), 0, 3); bStone = "";
                Toast("灵魂石等级已设为 " + ds.soulStoneLevel, false);
            }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            Lbl("天数", sLabel, 92f); Lbl(ds.days.ToString(), sValue, 120f);
            bDays = Field(bDays, 110f, "新数值");
            if (P("设定", 56f)) { ds.days = ClampInt(ParseLong(bDays, ds.days)); bDays = ""; Toast("天数已设为 " + ds.days, false); }
            if (B("+1天", 62f)) { ds.AddDays(1); Toast("天数 +1 → " + ds.days, false); }
            GUILayout.EndHorizontal();
            EndCard();

            BeginCard("一键操作", "生效后记得在游戏内存档");
            GUILayout.BeginHorizontal();
            if (BigBtn("全员满血满蓝"))
            {
                if (InGame(ds))
                {
                    for (int i = 0; i < ds.hp.Count && i < ds.maxHp.Count; i++) ds.hp[i] = ds.maxHp[i];
                    for (int i = 0; i < ds.mp.Count && i < ds.maxMp.Count; i++) ds.mp[i] = ds.maxMp[i];
                    SyncBattleBars(ds); RefreshHud(ds);
                    Toast("全员 HP / MP 已回满", false);
                }
                else Toast("需要先进入游戏", true);
            }
            if (BigBtn("全员属性 500"))
            {
                if (InGame(ds))
                {
                    SetAll(ds.str, 500L); SetAll(ds.def, 500L); SetAll(ds.agt, 500L); SetAll(ds.sp, 500L);
                    Toast("全员 STR / DEF / AGT / SP 已设为 500", false);
                }
                else Toast("需要先进入游戏", true);
            }
            if (BigBtn("金钱 999,999")) { ds.gold = 999999; RefreshHud(ds); Toast("金钱已设为 999,999", false); }
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (BigBtn("全部物品 +99")) AddAllItems(ds, 99);
            if (BigBtn("全部物品 +999")) AddAllItems(ds, 999);
            if (BigBtn("重新读取物品表")) { itemsDirty = true; BuildItemsIfNeeded(ds); Toast("物品表已重新读取，共 " + (items == null ? 0 : items.Count) + " 项", false); }
            GUILayout.EndHorizontal();
            Hint("「全部物品」会加入剧情关键道具，可能影响剧情判定。本游戏使用 Steam 云存档（userdata\\<账号>\\1592520\\remote），建议先用桌面管理器的「备份云存档」备份。");
            EndCard();
        }

        // ---------------- 属性 ----------------
        private void TabStats(DataSet ds)
        {
            if (ds == null || !InGame(ds))
            {
                BeginCard("尚未进入游戏", null);
                Hint("需要进入游戏（有角色数据）后才能修改属性。");
                EndCard();
                return;
            }

            int count = ds.memberNames != null ? ds.memberNames.Count : 0;
            if (count <= 0) count = 1;
            if (statMember >= count) statMember = count - 1;

            BeginCard("选择角色", count + " 名队员");
            GUILayout.BeginHorizontal();
            for (int i = 0; i < count; i++)
            {
                string nm;
                if (ds.memberNames != null && i < ds.memberNames.Count && !string.IsNullOrEmpty(ds.memberNames[i])) nm = ds.memberNames[i];
                else nm = (i == 0) ? "主角" : ("队友" + i);
                if (GUILayout.Button(nm, i == statMember ? sChipOn : sChip, GUILayout.Height(32f * s), GUILayout.MinWidth(90f * s), GUILayout.ExpandWidth(false)))
                {
                    statMember = i;
                    GUI.FocusControl(null);
                }
                if (i % 5 == 4 && i < count - 1) { GUILayout.FlexibleSpace(); GUILayout.EndHorizontal(); GUILayout.BeginHorizontal(); }
            }
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            EndCard();

            int idx = statMember;
            long cStr = 0, cDef = 0, cAgt = 0, cSp = 0;
            try { cStr = ds.GetSTR(); } catch (Exception) { }
            try { cDef = ds.GetDef(); } catch (Exception) { }
            try { cAgt = ds.GetAgt(idx); } catch (Exception) { }
            try { cSp = ds.GetSP(); } catch (Exception) { }

            BeginCard("基础数值", "实际值 = 基础值 × 装备/天赋加成");
            GUILayout.BeginHorizontal();
            GUILayout.Label("项目", sColHead, GUILayout.Width(100f * s));
            GUILayout.Label("基础值", sColHead, GUILayout.Width(110f * s));
            GUILayout.Label("实际值", sColHead, GUILayout.Width(90f * s));
            GUILayout.Label("新的基础值", sColHead);
            GUILayout.EndHorizontal();

            StatRow("HP", ds.hp, idx, ref bHp, -1);
            StatRow("最大 HP", ds.maxHp, idx, ref bMaxHp, -1);
            StatRow("MP", ds.mp, idx, ref bMp, -1);
            StatRow("最大 MP", ds.maxMp, idx, ref bMaxMp, -1);
            StatRow("力量 STR", ds.str, idx, ref bStr, idx == 0 ? cStr : -1);
            StatRow("防御 DEF", ds.def, idx, ref bDef, idx == 0 ? cDef : -1);
            StatRow("敏捷 AGT", ds.agt, idx, ref bAgt, cAgt > 0 ? cAgt : -1);
            StatRow("魔力 SP", ds.sp, idx, ref bSp, idx == 0 ? cSp : -1);

            Gap(6f);
            GUILayout.BeginHorizontal();
            if (BigBtn("本角色全部 9999"))
            {
                SetIdx(ds.hp, idx, 9999L); SetIdx(ds.maxHp, idx, 9999L);
                SetIdx(ds.mp, idx, 9999L); SetIdx(ds.maxMp, idx, 9999L);
                SetIdx(ds.str, idx, 9999L); SetIdx(ds.def, idx, 9999L);
                SetIdx(ds.agt, idx, 9999L); SetIdx(ds.sp, idx, 9999L);
                SyncBattleBars(ds); RefreshHud(ds);
                Toast("该角色全部数值已设为 9999", false);
            }
            if (BigBtn("同步战斗血条")) { SyncBattleBars(ds); Toast(InBattle(ds) ? "战斗血条已同步" : "当前不在战斗中", !InBattle(ds)); }
            GUILayout.EndHorizontal();
            EndCard();

            BeginCard("等级 / 熟练度", null);
            LevelRow("攻击等级", ds.attackLevel, ref bAtkLv, delegate (int v) { ds.attackLevel = v; });
            LevelRow("防御等级", ds.defenceLevel, ref bDefLv, delegate (int v) { ds.defenceLevel = v; });
            LevelRow("制作等级", ds.makingLevel, ref bMakeLv, delegate (int v) { ds.makingLevel = v; });
            LevelRow("魔法等级", ds.magicLevel, ref bMagLv, delegate (int v) { ds.magicLevel = v; });
            LevelRow("魔剑等级", ds.magicSwordLevel, ref bMagSwLv, delegate (int v) { ds.magicSwordLevel = v; });
            Gap(6f);
            GUILayout.BeginHorizontal();
            if (BigBtn("等级全部 99"))
            {
                ds.attackLevel = 99; ds.defenceLevel = 99; ds.makingLevel = 99;
                ds.magicLevel = 99; ds.magicSwordLevel = 99;
                Toast("五项等级已全部设为 99", false);
            }
            GUILayout.EndHorizontal();
            EndCard();
        }

        private void StatRow(string label, List<long> list, int idx, ref string buf, long computed)
        {
            long cur = 0L;
            if (list != null && idx < list.Count) cur = list[idx];

            GUILayout.BeginHorizontal();
            GUILayout.Label(label, sLabel, GUILayout.Width(100f * s), GUILayout.Height(RowH));
            GUILayout.Label(N(cur), sValue, GUILayout.Width(110f * s), GUILayout.Height(RowH));
            GUILayout.Label(computed >= 0L ? N(computed) : "—", sDim, GUILayout.Width(90f * s), GUILayout.Height(RowH));
            buf = Field(buf, 110f, "新数值");
            if (P("设定", 56f))
            {
                if (list != null && idx < list.Count && buf.Length > 0)
                {
                    list[idx] = ParseLong(buf, cur);
                    buf = "";
                    SyncBattleBars(DS);
                    RefreshHud(DS);
                    Toast(label + " 已设为 " + N(list[idx]), false);
                }
                else Toast("请先输入数值", true);
            }
            GUILayout.EndHorizontal();
        }

        private void LevelRow(string label, int cur, ref string buf, Action<int> apply)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, sLabel, GUILayout.Width(100f * s), GUILayout.Height(RowH));
            GUILayout.Label(cur.ToString(), sValue, GUILayout.Width(200f * s), GUILayout.Height(RowH));
            buf = Field(buf, 110f, "新等级");
            if (P("设定", 56f))
            {
                if (buf.Length > 0)
                {
                    int v = ClampInt(ParseLong(buf, cur));
                    apply(v);
                    buf = "";
                    Toast(label + " 已设为 " + v, false);
                }
                else Toast("请先输入数值", true);
            }
            GUILayout.EndHorizontal();
        }

        // ---------------- 物品 ----------------
        private void TabItems(DataSet ds)
        {
            if (ds == null)
            {
                BeginCard("尚未进入游戏", null);
                Hint("需要进入游戏后使用。");
                EndCard();
                return;
            }

            BuildItemsIfNeeded(ds);

            BeginCard("搜索与批量", null);
            GUILayout.BeginHorizontal();
            string before = itemSearch;
            itemSearch = TextBox(itemSearch, 300f, "输入物品名称或 ID 搜索…");
            if (itemSearch != before) itemPage = 0;
            if (B("清空", 62f)) { itemSearch = ""; itemPage = 0; GUI.FocusControl(null); }
            if (B("刷新", 62f)) { itemsDirty = true; }
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (BigBtn("全部物品 +99")) AddAllItems(ds, 99);
            if (BigBtn("全部物品 +999")) AddAllItems(ds, 999);
            GUILayout.EndHorizontal();
            EndCard();

            if (items == null || items.Count == 0)
            {
                BeginCard("物品列表", null);
                Hint("物品表尚未加载（请先进入游戏，或点「刷新」）。");
                EndCard();
                return;
            }

            string key = (itemSearch == null) ? "" : itemSearch.Trim().ToLowerInvariant();
            List<ItemEntry> filtered = new List<ItemEntry>();
            for (int i = 0; i < items.Count; i++)
            {
                ItemEntry e = items[i];
                if (key.Length == 0 || (e.Name != null && e.Name.ToLowerInvariant().IndexOf(key) >= 0)
                    || (e.Id != null && e.Id.ToLowerInvariant().IndexOf(key) >= 0))
                    filtered.Add(e);
            }

            const int pageSize = 15;
            int pages = Mathf.Max(1, (filtered.Count + pageSize - 1) / pageSize);
            if (itemPage >= pages) itemPage = pages - 1;
            if (itemPage < 0) itemPage = 0;

            BeginCard("物品列表", "共 " + filtered.Count + " 项");

            GUILayout.BeginHorizontal();
            if (B("◀ 上一页", 100f) && itemPage > 0) { itemPage--; scroll.y = 0f; }
            GUILayout.FlexibleSpace();
            GUILayout.Label("第 " + (itemPage + 1) + " / " + pages + " 页", sLabel, GUILayout.Height(RowH));
            GUILayout.FlexibleSpace();
            if (B("下一页 ▶", 100f) && itemPage < pages - 1) { itemPage++; scroll.y = 0f; }
            GUILayout.EndHorizontal();
            Gap(4f);

            GUILayout.BeginHorizontal(sRow);
            GUILayout.Label("物品名称", sColHead, GUILayout.Width(180f * s));
            GUILayout.Label("ID", sColHead, GUILayout.Width(90f * s));
            GUILayout.Label("持有", sColHead, GUILayout.Width(60f * s));
            GUILayout.Label("　添加", sColHead);
            GUILayout.EndHorizontal();

            int start = itemPage * pageSize;
            int end = Mathf.Min(filtered.Count, start + pageSize);
            for (int i = start; i < end; i++)
            {
                ItemEntry e = filtered[i];
                int have = 0;
                try { have = ds.CountItem(e.Id); } catch (Exception) { }

                GUILayout.BeginHorizontal(((i - start) % 2 == 1) ? sRowAlt : sRow);
                string nm = string.IsNullOrEmpty(e.Name) ? e.Id : e.Name;
                GUILayout.Label(nm, sItemName, GUILayout.Width(180f * s), GUILayout.Height(RowH));
                GUILayout.Label(e.Id, sItemId, GUILayout.Width(90f * s), GUILayout.Height(RowH));
                GUILayout.Label(N(have), sItemCount, GUILayout.Width(60f * s), GUILayout.Height(RowH));
                if (B("+1", 46f)) { ds.AddItem(e.Id, 1); Toast(nm + " +1", false); }
                if (B("+99", 54f)) { ds.AddItem(e.Id, 99); Toast(nm + " +99", false); }
                if (P("补到999", 80f))
                {
                    int diff = 999 - have;
                    if (diff > 0) { ds.AddItem(e.Id, diff); Toast(nm + " 已补到 999", false); }
                    else Toast(nm + " 已有 " + have + "，无需补充", false);
                }
                GUILayout.EndHorizontal();
            }
            EndCard();
        }

        private void BuildItemsIfNeeded(DataSet ds)
        {
            if (!itemsDirty && items != null) return;
            itemsDirty = false;
            items = new List<ItemEntry>();
            try
            {
                Data_ItemInfoList list = TableManager._DATA_ITEMINFO;
                if (list == null || list.m_Data == null) return;
                foreach (KeyValuePair<string, Data_ItemInfoRow> kv in list.m_Data)
                {
                    ItemEntry e = new ItemEntry();
                    e.Id = kv.Key;
                    try { e.Name = ds.GetItemNameText(kv.Key); } catch (Exception) { e.Name = ""; }
                    items.Add(e);
                }
                items.Sort(delegate (ItemEntry a, ItemEntry b)
                {
                    return string.Compare(a.Name, b.Name, StringComparison.Ordinal);
                });
            }
            catch (Exception ex)
            {
                Logger.LogWarning("[WS3Trainer] 读取物品表失败: " + ex.Message);
            }
        }

        private void AddAllItems(DataSet ds, int count)
        {
            if (ds == null) return;
            BuildItemsIfNeeded(ds);
            if (items == null || items.Count == 0) { Toast("物品表为空，请先进入游戏", true); return; }
            int n = 0;
            for (int i = 0; i < items.Count; i++)
            {
                string id = items[i].Id;
                if (string.IsNullOrEmpty(id)) continue;
                if (id.StartsWith("m#")) continue;
                try { ds.AddItem(id, count); n++; } catch (Exception) { }
            }
            Logger.LogInfo("[WS3Trainer] 已给 " + n + " 种物品各加 " + count);
            Toast("已给 " + n + " 种物品各加 " + count, false);
        }

        // ---------------- 战斗 ----------------
        private void TabBattle(DataSet ds)
        {
            BeginCard("战斗作弊", "开关会被记住，下次启动仍然有效");
            bool g = SwitchRow("无敌模式", "战斗伤害不扣主角 HP（剧情必败战请先关闭）", GodMode);
            if (g != GodMode) { GodMode = g; Toast("无敌模式 " + (g ? "已开启" : "已关闭"), false); }
            bool o = SwitchRow("一击必杀", "对敌人造成的伤害必定致死", OneHit);
            if (o != OneHit) { OneHit = o; Toast("一击必杀 " + (o ? "已开启" : "已关闭"), false); }
            bool m = SwitchRow("无限 MP", "主角 MP 始终保持满值", InfMp);
            if (m != InfMp) { InfMp = m; Toast("无限 MP " + (m ? "已开启" : "已关闭"), false); }
            bool p = SwitchRow("无限 SP", "主角魔力 SP 保持在 9999", InfSp);
            if (p != InfSp) { InfSp = p; Toast("无限 SP " + (p ? "已开启" : "已关闭"), false); }
            bool sp = SwitchRow("游戏加速", "全局加速，当前倍率 " + SpeedVal.ToString("0.0", CultureInfo.InvariantCulture) + "x", SpeedOn);
            if (sp != SpeedOn) { SpeedOn = sp; Toast("游戏加速 " + (sp ? "已开启" : "已关闭"), false); }

            GUILayout.BeginHorizontal();
            GUILayout.Label("加速倍率", sLabel, GUILayout.Width(100f * s), GUILayout.Height(RowH));
            for (int i = 0; i < SpeedPresets.Length; i++)
            {
                float v = SpeedPresets[i];
                bool on = Mathf.Abs(SpeedVal - v) < 0.01f;
                if (GUILayout.Button(v.ToString("0.0", CultureInfo.InvariantCulture) + "x", on ? sChipOn : sChip,
                    GUILayout.Width(70f * s), GUILayout.Height(RowH)))
                {
                    SpeedVal = v;
                    Toast("加速倍率 " + v.ToString("0.0", CultureInfo.InvariantCulture) + "x" + (SpeedOn ? "" : "（需打开「游戏加速」开关）"), false);
                }
            }
            GUILayout.EndHorizontal();
            EndCard();

            // 写回配置
            if (cGod.Value != GodMode) cGod.Value = GodMode;
            if (cOneHit.Value != OneHit) cOneHit.Value = OneHit;
            if (cInfMp.Value != InfMp) cInfMp.Value = InfMp;
            if (cInfSp.Value != InfSp) cInfSp.Value = InfSp;
            if (cSpeedOn.Value != SpeedOn) cSpeedOn.Value = SpeedOn;
            if (Math.Abs(cSpeedVal.Value - SpeedVal) > 0.05f) cSpeedVal.Value = SpeedVal;

            if (!InBattle(ds))
            {
                BeginCard("实时战斗状态", null);
                Hint("当前不在战斗中。进入战斗后，这里会显示双方血量，并可对单个敌人「秒杀」。");
                EndCard();
                return;
            }

            BeginCard("实时战斗状态", ds.bs.battleInfo.Count + " 个单位");
            for (int i = 0; i < ds.bs.battleInfo.Count; i++)
            {
                BattleInfo bi = ds.bs.battleInfo[i];
                if (bi == null) continue;
                bool ally = (bi.teamNum == 0);
                string nm = bi.gameObject != null ? bi.gameObject.name : "?";
                GUILayout.BeginHorizontal(sRow);
                GUILayout.Label(ally ? "我方" : "敌方", ally ? sTagAlly : sTagEnemy, GUILayout.Width(44f * s), GUILayout.Height(RowH));
                GUILayout.Label(nm, sLabel, GUILayout.Width(150f * s), GUILayout.Height(RowH));
                float frac = bi.maxHp > 0 ? (float)((double)bi.hp / bi.maxHp) : 0f;
                Bar(frac, ally ? tBarHp : tBarEnemy, "HP " + N(bi.hp) + " / " + N(bi.maxHp), 220f);
                GUILayout.Space(8f * s);
                if (!ally)
                {
                    if (P("秒杀", 64f))
                    {
                        try { bi.GetDamage(bi.hp + 100000L, 0); Toast(nm + " 已被秒杀", false); } catch (Exception) { }
                    }
                }
                else GUILayout.Label("MP " + N(bi.mp), sDim, GUILayout.Height(RowH));
                GUILayout.EndHorizontal();
            }
            EndCard();
        }

        // ---------------- 设置 ----------------
        private void TabSettings()
        {
            BeginCard("界面缩放", "以 1080p 为基准，高分屏自动放大");
            GUILayout.BeginHorizontal();
            GUILayout.Label("缩放", sLabel, GUILayout.Width(100f * s), GUILayout.Height(RowH));
            GUILayout.Label(userScale.ToString("0.0", CultureInfo.InvariantCulture) + "x", sValue, GUILayout.Width(80f * s), GUILayout.Height(RowH));
            if (B("－ 缩小", 90f)) SetScale(userScale - 0.1f);
            if (B("＋ 放大", 90f)) SetScale(userScale + 0.1f);
            if (B("恢复 1.0", 90f)) SetScale(1f);
            GUILayout.EndHorizontal();
            Hint("当前屏幕 " + Screen.width + "×" + Screen.height + "，实际缩放 "
                + s.ToString("0.00", CultureInfo.InvariantCulture) + "x。字太小就点「放大」。");
            EndCard();

            BeginCard("快捷键", "当前：" + hotkey);
            GUILayout.BeginHorizontal();
            for (int i = 0; i < HotkeyChoices.Length; i++)
            {
                KeyCode k = HotkeyChoices[i];
                if (GUILayout.Button(k.ToString(), k == hotkey ? sChipOn : sChip, GUILayout.Width(52f * s), GUILayout.Height(RowH)))
                {
                    hotkey = k;
                    cHotkey.Value = k.ToString();
                    Toast("快捷键已改为 " + k, false);
                }
            }
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            Hint("F9 固定用于写诊断日志，不能作为显示/隐藏键。");
            EndCard();

            BeginCard("窗口位置", "拖动标题栏即可移动，位置自动记住");
            GUILayout.BeginHorizontal();
            if (BigBtn("移到屏幕中央"))
            {
                winRect.x = (Screen.width - winRect.width) * 0.5f;
                winRect.y = (Screen.height - winRect.height) * 0.5f;
                SaveUiPos();
                Toast("窗口已居中", false);
            }
            if (BigBtn("移到左上角"))
            {
                winRect.x = 20f; winRect.y = 20f;
                SaveUiPos();
                Toast("窗口已移到左上角", false);
            }
            GUILayout.EndHorizontal();
            EndCard();

            BeginCard("关于", "喵喵之泉·改进版 v" + Version);
            Hint("· 直接读写游戏运行中的数据（DataSet / BattleSystem），改动立即生效；需在游戏内正常存档才会永久保存。");
            Hint("· 从 Steam 启动或直接运行游戏 exe 都会自动加载（BepInEx 注入，无需单独启动器）。");
            Hint("· 配置文件：BepInEx\\config\\ws3.trainer.enhanced.cfg");
            Hint("· 原版「喵喵之泉Tools v0.0.2」已停用（WitchSpring3GUIMod.dll.disabled），请勿同时启用两个插件。");
            Hint("· Steam 云存档兼容：插件与配置仅在游戏目录 BepInEx\\ 内，不向云存档目录写入任何额外文件。");
            Hint("· 排错：按 F9 把当前数值写入 BepInEx\\LogOutput.log（只读，不改数据）。");
            EndCard();
        }

        private void SetScale(float v)
        {
            userScale = Mathf.Clamp(Mathf.Round(v * 10f) / 10f, 0.7f, 2f);
            cScale.Value = userScale;
            Toast("界面缩放 " + userScale.ToString("0.0", CultureInfo.InvariantCulture) + "x", false);
        }
    }

    /// <summary>
    /// 战斗伤害入口补丁：无敌 / 一击必杀
    /// </summary>
    [HarmonyPatch(typeof(BattleInfo), "GetDamage", new Type[] { typeof(long), typeof(int) })]
    public static class Patch_GetDamage
    {
        public static bool Prefix(BattleInfo __instance, ref long power, ref long __result)
        {
            try
            {
                if (__instance == null) return true;

                // 我方阵营（teamNum == 0，含主角艾露迪与召唤玩偶）：无敌时跳过扣血
                if (TrainerPlugin.GodMode && __instance.teamNum == 0)
                {
                    TrainerPlugin.LogDamagePatch("无敌拦截", __instance, power);
                    __result = 0L;
                    return false;
                }

                // 敌人（teamNum != 0）：一击必杀时把伤害抬到超过其当前 HP
                if (TrainerPlugin.OneHit && __instance.teamNum != 0)
                {
                    long need = __instance.hp + 100000L;
                    if (power < need) power = need;
                    TrainerPlugin.LogDamagePatch("一击必杀", __instance, power);
                }
            }
            catch (Exception)
            {
            }
            return true;
        }
    }
}
