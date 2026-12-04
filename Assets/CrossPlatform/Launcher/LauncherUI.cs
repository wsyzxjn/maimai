using System;
using System.Collections;
using System.Linq;
using UnityEngine.EventSystems;
using Maimai.CrossPlatform.Content;
using Maimai.CrossPlatform.Controls;
using Maimai.CrossPlatform.Net;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Events;

namespace Maimai.CrossPlatform.Launcher
{
    internal sealed class LauncherUI : MonoBehaviour
    {
        private static readonly Color Ink = new Color32(231, 245, 251, 255), Muted = new Color32(157, 187, 203, 255),
                                      Cyan = new Color32(63, 224, 213, 255), Card = new Color32(23, 44, 62, 249),
                                      Field = new Color32(39, 64, 83, 255), Green = new Color32(128, 235, 174, 255),
                                      Amber = new Color32(255, 212, 134, 255), Red = new Color32(255, 154, 161, 255);
        private Font font;
        private Sprite rounded;
        private const int PanelPadding = 14, ColumnGap = 12, ScrollGutter = 20, MinCardWidth = 376;
        private RectTransform canvas, safeArea, shell, columns, sourceCard, playCard;
        private static RectTransform cornerButtonRect;
        private LauncherCardLayout cards;
        private ScrollRect scroll;
        private Rect lastSafeArea;
        private Vector2Int lastScreen;
        private float readingOffset, lastScrollY;
        private bool readingPlayCard;
        private InputField rootField;
        private Text state, titleState, footerHint, offset, cache;
        private Button submit;
        private LauncherSettings edit;
        private LauncherBootstrap host;
        private bool playing, sources, valid;
        private int revision;
        private Coroutine debounce;

        private static RectTransform Node(string name, Transform parent)
        {
            var rt = (RectTransform) new GameObject(name, typeof(RectTransform)).transform;
            rt.SetParent(parent, false);
            return rt;
        }
        private static void Stretch(RectTransform rt, float pad = 0)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.one * pad;
            rt.offsetMax = Vector2.one * -pad;
        }
        private static LayoutElement Size(RectTransform rt, float height = -1, float flex = 0)
        {
            var el = rt.gameObject.AddComponent<LayoutElement>();
            el.layoutPriority = 2;
            el.preferredHeight = height;
            el.minHeight = height;
            el.flexibleWidth = flex;
            return el;
        }
        private static void Layout(HorizontalOrVerticalLayoutGroup group, int gap, int padding = 0)
        {
            group.padding = new RectOffset(padding, padding, padding, padding);
            group.spacing = gap;
            group.childControlWidth = group.childControlHeight = true;
            group.childForceExpandWidth = true;
            group.childForceExpandHeight = false;
            group.childAlignment = TextAnchor.UpperLeft;
        }
        private Image Surface(RectTransform rt, Color color, bool corners = true)
        {
            var image = rt.gameObject.AddComponent<Image>();
            image.color = color;
            if (corners)
            {
                image.sprite = rounded;
                image.type = Image.Type.Sliced;
            }
            return image;
        }
        private void InitAssets()
        {
            if (font)
                return;
            font = Resources.Load<Font>("NotoSansSC-Bold")
                ?? Resources.Load<Font>("NotoSansSC-Bold-Web")
                ?? Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            const int n = 32;
            var texture = new Texture2D(n, n, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            var pixels = new Color32[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float dx = Mathf.Max(0, Mathf.Abs(x + .5f - 16) - 5),
                          dy = Mathf.Max(0, Mathf.Abs(y + .5f - 16) - 5);
                    pixels[y * n + x] = new Color(1, 1, 1, Mathf.Clamp01(11.5f - Mathf.Sqrt(dx * dx + dy * dy)));
                }
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            rounded = Sprite.Create(texture, new Rect(0, 0, n, n), Vector2.one * .5f, 100, 0, SpriteMeshType.FullRect,
                                    Vector4.one * 12);
        }
        private RectTransform CanvasRoot()
        {
            InitAssets();
            var root = Node("Sinmai UI", transform);
            var c = root.gameObject.AddComponent<Canvas>();
            c.renderMode = RenderMode.ScreenSpaceOverlay;
            c.sortingOrder = 32000;
            root.gameObject.AddComponent<GraphicRaycaster>();
            safeArea = Node("Safe area", root);
            Stretch(safeArea);
            lastScreen = Vector2Int.zero;
            return root;
        }
        private Text TextOn(RectTransform rt, string value, int size, Color color, TextAnchor align)
        {
            var t = rt.gameObject.AddComponent<Text>();
            t.font = font;
            t.text = value;
            t.fontSize = size;
            t.color = color;
            t.alignment = align;
            t.raycastTarget = false;
            t.supportRichText = false;
            return t;
        }
        private Text Label(Transform parent, string value, int size = 17,
                           Color? color = null) => TextOn(Node("Label", parent), value, size, color ?? Ink,
                                                          TextAnchor.MiddleLeft);
        private Button Action(Transform parent, string value, UnityAction click, bool accent = false, float height = 40)
        {
            var rt = Node(value, parent);
            Size(rt, height, 1).minWidth = 0;
            var image = Surface(rt, accent ? Cyan : Field);
            var b = rt.gameObject.AddComponent<Button>();
            b.targetGraphic = image;
            var text = Node("Title", rt);
            Stretch(text, 2);
            TextOn(text, value, 16, accent ? Card : Ink, TextAnchor.MiddleCenter);
            b.onClick.AddListener(click);
            return b;
        }
        private RectTransform Row(Transform parent)
        {
            var row = Node("Row", parent);
            var group = row.gameObject.AddComponent<HorizontalLayoutGroup>();
            Layout(group, 6);
            group.childForceExpandWidth = false;
            return row;
        }
        private InputField InputBox(Transform parent, string value, UnityAction<string> update, int limit = 0)
        {
            var rt = Node("Input", parent);
            var size = Size(rt, 42, 1);
            size.minWidth = 0;
            size.preferredWidth = 0;
            var image = Surface(rt, Field);
            var input = rt.gameObject.AddComponent<InputField>();
            input.targetGraphic = image;
            var label = Node("Value", rt);
            Stretch(label);
            label.offsetMin = new Vector2(10, 0);
            label.offsetMax = new Vector2(-10, 0);
            input.textComponent = TextOn(label, "", 16, Ink, TextAnchor.MiddleLeft);
            input.text = value ?? "";
            input.characterLimit = limit;
            input.onValueChanged.AddListener(update);
            return input;
        }
        private void Choices(Transform parent, string[] values, int current, Action<int> select)
        {
            var row = Row(parent);
            var buttons = new Button[values.Length];
            void Paint(int selected)
            {
                for (int i = 0; i < buttons.Length; i++)
                {
                    buttons[i].image.color = i == selected ? Cyan : Field;
                    buttons[i].GetComponentInChildren<Text>().color = i == selected ? Card : Muted;
                }
            }
            for (int i = 0; i < values.Length; i++)
            {
                int id = i;
                buttons[i] = Action(row, values[i],
                                    () =>
                                    {
                                        Paint(id);
                                        select(id);
                                    });
            }
            Paint(current);
        }
        private RectTransform Section(string title)
        {
            var rt = Node(title, columns);
            Surface(rt, Card);
            var size = Size(rt, -1, 1);
            size.minWidth = 0;
            size.preferredWidth = 0;
            Layout(rt.gameObject.AddComponent<VerticalLayoutGroup>(), 7, 18);
            Label(rt, title, 23, Cyan);
            return rt;
        }
        internal void Hide(bool corner, Action open)
        {
            revision++;
            if (debounce != null)
            {
                StopCoroutine(debounce);
                debounce = null;
            }
            cornerButtonRect = null;
            if (canvas)
            {
                canvas.gameObject.SetActive(false);
                Destroy(canvas.gameObject);
            }
            canvas = shell = sourceCard = playCard = null;
            readingOffset = lastScrollY = 0;
            readingPlayCard = false;
            if (!corner)
                return;
            canvas = CanvasRoot();
            var b = Action(safeArea, "设置", () => open());
            b.image.color = new Color32(23, 44, 62, 188);
            var rt = (RectTransform)b.transform;
            rt.anchorMin = rt.anchorMax = rt.pivot = Vector2.one;
            rt.sizeDelta = new Vector2(76, 44);
            rt.anchoredPosition = new Vector2(-12, -12);
            cornerButtonRect = rt;
        }
        internal static bool IsScreenPointOverCornerButton(Vector2 screenPos)
        {
            return cornerButtonRect != null && cornerButtonRect.gameObject.activeInHierarchy &&
                   RectTransformUtility.RectangleContainsScreenPoint(cornerButtonRect, screenPos, null);
        }
        private void OnDestroy()
        {
            cornerButtonRect = null;
        }
        internal void Show(LauncherBootstrap owner, bool inGame, bool includeSource, string error)
        {
            host = owner;
            playing = inGame;
            sources = includeSource;
            edit = owner.Settings.Copy();
            if (playing)
                edit.Viewport = CabinetViewport.Mode;
            Render(error);
        }
        private void Render(string error = null)
        {
            Hide(false, null);
            valid = !sources;
            canvas = CanvasRoot();
            var backdrop = Node("Backdrop", canvas);
            backdrop.SetAsFirstSibling();
            Stretch(backdrop);
            Surface(backdrop, new Color32(10, 25, 39, playing ? (byte)235 : (byte)255), false);
            shell = Node("Panel", safeArea);
            Stretch(shell);
            Layout(shell.gameObject.AddComponent<VerticalLayoutGroup>(), 8, PanelPadding);
            Label(shell, playing ? "Sinmai   /   快捷设置" : "Sinmai   /   游戏启动器", 32);
            var scrollNode = Node("Scroll", shell);
            var scrollSize = Size(scrollNode, 0);
            scrollSize.flexibleHeight = 1;
            scroll = scrollNode.gameObject.AddComponent<ScrollRect>();
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 32;
            var viewport = Node("Viewport", scrollNode);
            viewport.pivot = Vector2.up;
            Stretch(viewport);
            Surface(viewport, Color.clear, false);
            viewport.gameObject.AddComponent<RectMask2D>();
            var content = Node("Content", viewport);
            content.anchorMin = new Vector2(0, 1);
            content.anchorMax = Vector2.one;
            content.pivot = new Vector2(.5f, 1);
            content.sizeDelta = Vector2.zero;
            columns = content;
            cards = content.gameObject.AddComponent<LauncherCardLayout>();
            Layout(cards, ColumnGap);
            content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            scroll.viewport = viewport;
            scroll.content = content;
            var rail = Node("Scrollbar", scrollNode);
            rail.anchorMin = new Vector2(1, 0);
            rail.anchorMax = Vector2.one;
            rail.pivot = Vector2.right;
            rail.offsetMin = new Vector2(-14, 0);
            rail.offsetMax = Vector2.zero;
            Surface(rail, Field);
            var thumb = Node("Thumb", rail);
            Stretch(thumb);
            var handle = Surface(thumb, Muted);
            var bar = rail.gameObject.AddComponent<Scrollbar>();
            bar.direction = Scrollbar.Direction.BottomToTop;
            bar.targetGraphic = handle;
            bar.handleRect = thumb;
            scroll.verticalScrollbar = bar;
            scroll.verticalScrollbarSpacing = ScrollGutter - 14;
            scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHideAndExpandViewport;
            if (sources)
                BuildSource();
            BuildPlay();
            footerHint = Label(playCard, playing && sources ? "资源目录与服务器将在下次启动时使用。" : "", 15, Amber);
            footerHint.gameObject.SetActive(playing && sources);
            var footer = Row(shell);
            if (playing)
                Action(footer, "返回游戏", host.Close);
            submit = Action(footer, playing ? "保存设置" : "保存并开始游戏", Submit, true, 48);
            submit.interactable = valid;
            if (sources && edit.Mode == SourceMode.LocalDirectory && !string.IsNullOrWhiteSpace(edit.DataRoot))
                QueueCheck();
            if (!string.IsNullOrEmpty(error))
                Report(error, Red);
        }
        private void Update()
        {
            // uGUI directional navigation follows the layout. Tab also reaches fields in reading order.
            if (!shell || !Input.GetKeyDown(KeyCode.Tab) || !EventSystem.current)
                return;
            var controls = shell.GetComponentsInChildren<Selectable>().Where(s => s.IsInteractable()).ToArray();
            if (controls.Length == 0)
                return;
            var current = EventSystem.current.currentSelectedGameObject;
            int index = Array.FindIndex(controls, s => s.gameObject == current);
            int step = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift) ? -1 : 1;
            var next = controls[(index + step + controls.Length) % controls.Length];
            next.Select();
            if (next.transform.IsChildOf(columns))
            {
                var bounds = RectTransformUtility.CalculateRelativeRectTransformBounds(scroll.viewport, next.transform);
                var view = scroll.viewport.rect;
                float delta = bounds.max.y > view.yMax ? view.yMax - bounds.max.y : Mathf.Max(0, view.yMin - bounds.min.y);
                if (delta != 0)
                {
                    scroll.StopMovement();
                    columns.anchoredPosition += Vector2.up * delta;
                }
            }
        }
        private float PlayCardTop => -playCard.anchoredPosition.y - (1 - playCard.pivot.y) * playCard.rect.height;

        private void LateUpdate()
        {
            if (!canvas)
                return;
            var screen = new Vector2Int(Screen.width, Screen.height);
            var safe = Screen.safeArea;
            if (screen.x <= 0 || screen.y <= 0 || safe.width <= 0 || safe.height <= 0)
                return;
            if (screen == lastScreen && safe == lastSafeArea)
            {
                if (shell && Mathf.Abs(scroll.content.anchoredPosition.y - lastScrollY) > .1f)
                {
                    lastScrollY = scroll.content.anchoredPosition.y;
                    float playTop = PlayCardTop;
                    readingPlayCard = sources && cards.Stacked && lastScrollY >= playTop;
                    readingOffset = Mathf.Max(0, lastScrollY - (readingPlayCard ? playTop : 0));
                }
                return;
            }
            lastScreen = screen;
            lastSafeArea = safe;
            if (EventSystem.current)
            {
                float dpi = Screen.dpi > 0f ? Screen.dpi : 110f;
                EventSystem.current.pixelDragThreshold = Mathf.Max(10, Mathf.RoundToInt(dpi / 14f));
            }
            // Keep ordinary desktop text near native size, scale up on dense displays,
            // and retain a usable form width and scrolling region in very small windows.
            float scale = Mathf.Min(safe.width / 420, safe.height / 840);
            float density = Mathf.Clamp(Screen.dpi / 110f, 1, 2);
            scale = Mathf.Min(Mathf.Max(.92f * density, scale), Mathf.Min(safe.width / 320, safe.height / 250));
            canvas.GetComponent<Canvas>().scaleFactor = scale;
            safeArea.anchorMin = new Vector2(safe.xMin / screen.x, safe.yMin / screen.y);
            safeArea.anchorMax = new Vector2(safe.xMax / screen.x, safe.yMax / screen.y);
            if (!shell)
                return;
            float width = safe.width / scale;
            bool stacked = !sources || width < PanelPadding * 2 + ScrollGutter + ColumnGap + MinCardWidth * 2;
            cards.SetStacked(stacked);
            float marginX = Mathf.Max(0, (width - (stacked ? 660 : 1200)) / 2);
            float marginY = Mathf.Max(0, (safe.height / scale - (stacked ? 760 : 680)) / 2);
            shell.offsetMin = new Vector2(marginX, marginY);
            shell.offsetMax = -shell.offsetMin;
            // Reflow the existing controls before mapping the reading position into the new viewport.
            Canvas.ForceUpdateCanvases();
            float maxY = Mathf.Max(0, columns.rect.height - scroll.viewport.rect.height);
            lastScrollY = Mathf.Clamp(readingOffset + (readingPlayCard ? PlayCardTop : 0), 0, maxY);
            columns.anchoredPosition = new Vector2(0, lastScrollY);
        }
        private void BuildSource()
        {
            sourceCard = Section("资源来源");
            if (LauncherSettings.SupportsLocal)
                Choices(sourceCard, new[] { "本地目录", "远程资源服" }, (int)edit.Mode,
                        i =>
                        {
                            if (edit.Mode == (SourceMode)i)
                                return;
                            edit.Mode = (SourceMode)i;
                            Render();
                        });
            if (edit.Mode == SourceMode.LocalDirectory)
            {
                rootField = PathField("SDEZ 数据目录", edit.DataRoot, value => edit.DataRoot = value);
                PathField("增量曲包目录（可选）", edit.OptionRoot, value => edit.OptionRoot = value);
                state = Label(sourceCard, "选择包含 A000 的目录，也可以粘贴路径。", 16, Amber);
            }
            else
            {
                Label(sourceCard, "资源服务器地址");
                InputBox(sourceCard, edit.ContentServerUrl,
                         value =>
                         {
                             edit.ContentServerUrl = value;
                             Invalidate();
                         });
                Label(sourceCard, "API Token（可选）");
                var token = InputBox(sourceCard, edit.ApiToken, value =>
                {
                    edit.ApiToken = value;
                    Invalidate();
                });
                token.contentType = InputField.ContentType.Password;
                token.ForceLabelUpdate();
                Action(sourceCard, "测试连接", Check);
                state = Label(sourceCard, "测试服务状态与资源清单后即可开始。", 16, Amber);
            }
        }
        private InputField PathField(string title, string value, Action<string> assign)
        {
            Label(sourceCard, title);
            var row = Row(sourceCard);
            var input = InputBox(row, value,
                                 s =>
                                 {
                                     assign(s);
                                     QueueCheck();
                                 });
            if (NativeFolderPicker.Available)
            {
                var b = Action(row, "选择文件夹",
                               async () =>
                               {
                                   try
                                   {
                                       var path = await NativeFolderPicker.Choose();
                                       if (path != null && input)
                                           input.text = path;
                                   }
                                   catch (Exception e)
                                   {
                                       Report(e.Message, Red);
                                   }
                               });
                var size = b.GetComponent<LayoutElement>();
                size.flexibleWidth = 0;
                size.minWidth = size.preferredWidth = 96;
            }
            return input;
        }
        private void Invalidate()
        {
            revision++;
            valid = false;
            submit.interactable = false;
            Report(edit.Mode == SourceMode.LocalDirectory ? "正在检查目录…" : "请重新测试连接", Amber);
        }
        private void QueueCheck()
        {
            Invalidate();
            if (debounce != null)
                StopCoroutine(debounce);
            debounce = StartCoroutine(DelayedCheck());
        }
        private IEnumerator DelayedCheck()
        {
            yield return new WaitForSecondsRealtime(.35f);
            debounce = null;
            Check();
        }
        private async void Check()
        {
            int id = ++revision;
            var snapshot = edit.Copy();
            valid = false;
            submit.interactable = false;
            Report("正在校验资源…", Amber);
            try
            {
                string result = await LauncherSource.Inspect(snapshot);
                if (id != revision)
                    return;
                if (snapshot.Mode == SourceMode.LocalDirectory)
                {
                    if (edit.DataRoot != snapshot.DataRoot)
                        result = "已定位 StreamingAssets\n" + result;
                    edit.DataRoot = snapshot.DataRoot;
                    edit.OptionRoot = snapshot.OptionRoot;
                    rootField.SetTextWithoutNotify(edit.DataRoot);
                }
                else
                    edit.ContentServerUrl = snapshot.ContentServerUrl;
                valid = true;
                submit.interactable = true;
                Report(result, Green);
            }
            catch (Exception e)
            {
                if (id == revision)
                    Report(e.Message, Red);
            }
        }
        private void Report(string message, Color color)
        {
            if (state)
            {
                state.text = message;
                state.color = color;
            }
        }
        private void BuildPlay()
        {
            playCard = Section("游玩设置");
            Label(playCard, "机台视口");
            Choices(playCard, new[] { "完整竖屏", "纯圆屏", "双屏全景" }, (int)edit.Viewport,
                    i => edit.Viewport = (CabinetViewport.Layout)i);
            Label(playCard, "触屏判定范围");
            int[] touchRadii = { 22, 32, 44 };
            int radiusIndex = edit.TouchRadius <= 26 ? 0 : edit.TouchRadius >= 38 ? 2 : 1;
            Choices(playCard, new[] { "紧凑", "标准", "宽松" }, radiusIndex,
                    i => edit.TouchRadius = touchRadii[i]);
            Label(playCard, "触控反馈显示");
            Choices(playCard, new[] { "关闭", "按下高亮", "显示分区" }, (int)edit.TouchOverlay,
                    i => edit.TouchOverlay = (TouchOverlayMode)i);
            offset = Label(playCard, OffsetLabel());
            var sliderRoot = Node("音频偏移", playCard);
            Size(sliderRoot, 32);
            Surface(sliderRoot, Color.clear, false);
            var track = Node("Track", sliderRoot);
            Stretch(track);
            track.offsetMin = new Vector2(6, 12);
            track.offsetMax = new Vector2(-6, -12);
            Surface(track, Field);
            var zone = Node("Handle area", sliderRoot);
            Stretch(zone);
            zone.offsetMin = new Vector2(10, 0);
            zone.offsetMax = new Vector2(-10, 0);
            var knob = Node("Handle", zone);
            knob.sizeDelta = new Vector2(20, -8);
            var handle = Surface(knob, Cyan);
            var slider = sliderRoot.gameObject.AddComponent<Slider>();
            slider.handleRect = knob;
            slider.targetGraphic = handle;
            slider.minValue = -100;
            slider.maxValue = 100;
            slider.wholeNumbers = true;
            slider.SetValueWithoutNotify(edit.AudioOffsetMs);
            slider.onValueChanged.AddListener(v =>
                                              {
                                                  edit.AudioOffsetMs = (int)v;
                                                  offset.text = OffsetLabel();
                                              });
            Label(playCard, "本地 Aime 昵称");
            InputBox(playCard, edit.Nickname, v => edit.Nickname = v, 16);
            Label(playCard, "存档模式");
            Choices(playCard, new[] { "离线本地", "联机私服" }, edit.OnlineServerEnabled ? 1 : 0,
                    i =>
                    {
                        bool online = i == 1;
                        if (edit.OnlineServerEnabled == online)
                            return;
                        edit.OnlineServerEnabled = online;
                        Render();
                    });
            if (edit.OnlineServerEnabled)
            {
                Label(playCard, "私服地址（CF / EO / 本地）");
                InputBox(playCard, edit.TitleServerUrl, v => edit.TitleServerUrl = v);
                Label(playCard, "Aime 卡号（20位，留空自动分配）");
                InputBox(playCard, edit.AimeAccessCode, v => edit.AimeAccessCode = v, 20);
                var titleActions = Row(playCard);
                Action(titleActions, "测试私服连接", CheckTitleServer);
                if (!string.IsNullOrWhiteSpace(edit.PlayerUuid) || !string.IsNullOrWhiteSpace(edit.AimeAccessCode))
                {
                    Action(titleActions, "复制存档链接", () =>
                    {
                        string share = TitleServerClient.ShareableSaveUrl();
                        if (!string.IsNullOrEmpty(share))
                        {
                            GUIUtility.systemCopyBuffer = share;
                            if (titleState)
                            {
                                titleState.text = "已复制存档凭证：" + share;
                                titleState.color = Green;
                            }
                        }
                    });
                }
                string uuidHint = string.IsNullOrWhiteSpace(edit.PlayerUuid)
                    ? "支持 Cloudflare Workers / EdgeOne Pages / 本地 Node。"
                    : $"当前云存档 UUID：{edit.PlayerUuid}";
                titleState = Label(playCard, uuidHint, 15, Amber);
            }
            else
            {
                titleState = null;
            }
            Choices(playCard, new[] { "自动刷卡", "手动进场" }, edit.AutoAime ? 0 : 1, i => edit.AutoAime = i == 0);
            var corner = Action(playCard, CornerLabel(),
                                () =>
                                {});
            corner.onClick.AddListener(() =>
                                       {
                                           edit.CornerEntry = !edit.CornerEntry;
                                           corner.GetComponentInChildren<Text>().text = CornerLabel();
                                       });
            if (playing)
            {
                var quick = Row(playCard);
                Action(quick, "刷本地卡", () =>
                {
                    Profiles.LocalAime.RequestManualTap();
                    host.Close();
                });
                Action(quick, "投币 (+1)", () =>
                {
                    AMDaemon.Credit.InsertCoin();
                    host.Close();
                });
            }
            Label(playCard,
                  "触屏   多点触控 · 滑条补帧 · 菜单点外环 A1–A8 映射实体键\n" +
                  "键盘   外环 E D C X Z A Q W   进场 Enter / Space   刷卡 F4\n" +
                  "快捷   投币 5 / F3     视口 F6     设置 F10 / 角落按钮",
                  15, Muted);
            var row = Row(playCard);
            cache = Label(row, "", 15, Muted);
            Cache(false);
            var cacheText = Size((RectTransform)cache.transform, -1, 1);
            cacheText.minWidth = cacheText.preferredWidth = 0;
            var clearSize = Action(row, "清理缓存", () => Cache(true)).GetComponent<LayoutElement>();
            clearSize.flexibleWidth = 0;
            clearSize.minWidth = clearSize.preferredWidth = 96;
            if (playing && !sources)
                Action(playCard, "更换资源目录或服务器",
                       () =>
                       {
                           sources = true;
                           Render();
                       });
        }
        private string OffsetLabel() => $"音频偏移   {edit.AudioOffsetMs:+0;-0;0} ms（正值提前谱面）";
        private string CornerLabel() => "角落设置入口   " + (edit.CornerEntry ? "开启" : "关闭");
        private async void CheckTitleServer()
        {
            if (!titleState)
                return;
            titleState.text = "正在测试私服连接…";
            titleState.color = Amber;
            try
            {
                string summary = await TitleServerClient.Inspect(edit);
                if (titleState)
                {
                    titleState.text = summary;
                    titleState.color = Green;
                }
            }
            catch (Exception e)
            {
                if (titleState)
                {
                    titleState.text = e.Message;
                    titleState.color = Red;
                }
            }
        }
        private void Cache(bool clear)
        {
            try
            {
                if (clear && ContentProviderRegistry.Current != null)
                {
                    ContentProviderRegistry.Current.ReleaseUnused(0, 0);
                    ContentProviderRegistry.Current.ReleaseUnused();
                }
                long bytes = LauncherMediaCache.DiskBytes(clear);
                cache.text = (clear ? "已清理 · " : "") + $"磁盘缓存 {bytes/1048576d:0.#} MB";
            }
            catch (Exception e)
            {
                cache.text = e.Message;
            }
        }
        private void Submit()
        {
            if (!valid)
                return;
            if (string.IsNullOrWhiteSpace(edit.Nickname))
                edit.Nickname = "LOCAL";
            try
            {
                submit.interactable = false;
                host.Submit(edit.Copy());
                if (!playing && submit)
                {
                    canvas.gameObject.AddComponent<CanvasGroup>().interactable = false;
                    submit.GetComponentInChildren<Text>().text = "正在加载资源…";
                }
            }
            catch (Exception e)
            {
                submit.interactable = true;
                footerHint.gameObject.SetActive(true);
                footerHint.text = e.Message;
            }
        }
    }
}
