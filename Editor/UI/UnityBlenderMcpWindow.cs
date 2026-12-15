using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using UnityBlenderMcp.Editor.Blender;
using UnityBlenderMcp.Editor.Config;
using UnityBlenderMcp.Editor.Pipeline;
using UnityBlenderMcp.Editor.Server;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace UnityBlenderMcp.Editor.UI
{
    /// <summary>
    /// Modern UI Toolkit Editor Window for Unity Blender MCP.
    /// Features:
    /// - Persistent Topbar (status dot, MCP URL pill + quick copy, sliding server toggle, pipeline badge, settings drawer)
    /// - In-plugin GitHub Update Checker with one-click UPM self-update banner
    /// - 4 Tabs: Workspace / AI Setup / MCP Tools / Activity Logs
    /// - Persistent Footer (version, check updates, live stats pill, segmented 中文/EN language switch, GitHub link)
    /// - Right-side slide-in Settings Drawer
    /// </summary>
    public sealed class UnityBlenderMcpWindow : EditorWindow
    {
        private const string PackageUssPath = "Packages/com.starrdream.unity-blender-mcp/Editor/UI/UnityBlenderMcpWindow.uss";
        private const string BlenderDownloadUrl = "https://www.blender.org/download/";

        [SerializeField] private int _activeTab;
        [SerializeField] private int _configPreviewMode; // 0 = HTTP, 1 = Stdio Project, 2 = Stdio Global

        private VisualElement _root;
        private IVisualElementScheduledItem _pollItem;
        private IVisualElementScheduledItem _toastHideItem;
        private volatile bool _blenderRunningCached;
        private int _pingInFlight;
        private bool _isRenderingPreview;
        private bool _isStartingBlender;
        private int _lastLogCount = -1;
        private bool _updateBannerDismissed;
        private bool _drawerOpen;
        private Texture2D _previewTexture;
        private string _lastPreviewFilePath = "";

        // Topbar elements
        private VisualElement _statusDot;
        private Label _urlLabel;
        private Button _urlCopyBtn;
        private VisualElement _serverSwitch;
        private Label _serverStatusText;
        private Label _pipelineBadge;
        private Button _settingsBtn;

        // Update banner & toast
        private VisualElement _updateBanner;
        private Label _updateBannerText;
        private Button _updateNowBtn;
        private Button _updateViewBtn;
        private VisualElement _toastBar;
        private Label _toastLabel;

        // Tabs
        private readonly Button[] _tabBtns = new Button[4];
        private readonly VisualElement[] _tabUnderlines = new VisualElement[4];
        private readonly VisualElement[] _tabPanes = new VisualElement[4];

        // Workspace tab
        private Label _cardUnityTitle, _cardUnitySub;
        private Label _kvProjectKey, _kvProjectVal;
        private Label _kvUnityKey, _kvUnityVal;
        private Label _kvPipeKey, _kvPipeVal;
        private Label _kvPortKey, _kvPortVal;
        private Label _cardBlenderTitle, _cardBlenderSub;
        private Label _blenderBadge;
        private Label _kvBlenderStateKey, _kvBlenderStateVal;
        private Label _kvBlenderVerKey, _kvBlenderVerVal;
        private Label _kvBlenderExeKey, _kvBlenderExeVal;
        private Button _warmupBlenderBtn, _stopBlenderBtn, _openGuiBtn, _workspaceDownloadBlenderBtn;
        private Label _cardQuickTitle, _cardQuickSub;
        private Button _resetSceneBtn, _renderPreviewBtn, _openOutputBtn, _refreshAssetsBtn;
        private VisualElement _previewCard;
        private Label _cardPreviewTitle;
        private Image _previewImage;
        private Button _revealPreviewBtn;

        // AI Config tab
        private Label _aiHttpTitle, _aiHttpBadge, _aiHttpDesc;
        private Button _aiHttpCopyBtn, _aiWriteMcpBtn;
        private Label _aiStdioTitle, _aiStdioBadge, _aiStdioDesc;
        private Button _aiStdioCopyBtn, _aiCopyScriptBtn;
        private Label _aiPreviewTitle;
        private Button _previewModeHttpBtn, _previewModeStdioBtn, _previewModeGlobalBtn, _previewCopyBtn;
        private TextField _codePreviewField;
        private Label _aiPromptTitle, _aiPromptBody;
        private Button _aiPromptCopyBtn;

        // Tools tab
        private TextField _toolsSearchField;
        private Label _toolsSearchPlaceholder;
        private Label _toolsCountLabel;
        private ScrollView _toolsListScroll;

        // Logs tab
        private TextField _logsSearchField;
        private Label _logsSearchPlaceholder;
        private Button _logsCopyBtn, _logsClearBtn;
        private ScrollView _logsListScroll;
        private Label _logsEmptyLabel;

        // Footer
        private Label _versionTag;
        private Button _footerUpdateBtn;
        private Label _footerCallsVal, _footerOkVal, _footerBlenderVal;
        private Button _langZhBtn, _langEnBtn, _githubBtn;

        // Settings Drawer
        private VisualElement _drawerMask;
        private VisualElement _drawer;
        private Label _drawerTitle;
        private Label _secServer, _secBlender, _secPipeline, _secGuardrails, _secUpdate;
        private Toggle _togAutoStartMcp, _togAutoFallbackPort, _togKeepAliveUnfocused;
        private Toggle _togAutoStartBlender;
        private Toggle _togAutoUv, _togBakeProc, _togAutoAnim, _togAutoPrefab, _togAutoSpawn, _togReuseInstance, _togKeepBlend;
        private Toggle _togAutoDecimate, _togProtectMats, _togAllowPython, _togRestrictOutput, _togVerbose, _togAutoCheckUpdate;
        private IntegerField _fieldMcpPort, _fieldToolTimeout, _fieldBlenderPort, _fieldMaxPolyWarn;
        private TextField _fieldBlenderExe, _fieldOutputFolder;
        private Button _btnBrowseBlender, _btnRescanBlender, _btnDrawerDownloadBlender, _btnChooseOutputFolder, _btnApplyPorts, _btnDrawerCheckUpdate, _btnResetDefaults;
        private DropdownField _popupPreviewRes, _popupPreviewSamples, _popupCollider, _popupRig, _popupBakeRes;
        private Label _drawerUpdateStatusLabel;

        [MenuItem("Window/Unity Blender MCP", false, 200)]
        public static void OpenWindow()
        {
            var win = GetWindow<UnityBlenderMcpWindow>(Localization.T("window_title"));
            win.minSize = new Vector2(420f, 460f);
            win.Show();
        }

        private void OnEnable()
        {
            Localization.LanguageChanged += OnLanguageChanged;
            UpdateChecker.StateChanged += OnUpdateStateChanged;
            UpdateChecker.UpmUpdateFinished += OnUpmUpdateFinished;

            if (UnityBlenderMcpSettings.Instance.autoCheckUpdatesOnStartup &&
                UpdateChecker.Status == UpdateCheckStatus.Idle)
            {
                UpdateChecker.CheckForUpdatesAsync(manual: false);
            }
        }

        private void OnDisable()
        {
            Localization.LanguageChanged -= OnLanguageChanged;
            UpdateChecker.StateChanged -= OnUpdateStateChanged;
            UpdateChecker.UpmUpdateFinished -= OnUpmUpdateFinished;
            _pollItem?.Pause();
            _pollItem = null;
            _toastHideItem?.Pause();
            _toastHideItem = null;
            if (_previewTexture != null)
            {
                DestroyImmediate(_previewTexture);
                _previewTexture = null;
            }
        }

        public void CreateGUI()
        {
            rootVisualElement.Clear();
            LoadStylesheet();

            _root = new VisualElement();
            _root.AddToClassList("ubm-root");
            if (!EditorGUIUtility.isProSkin)
                _root.AddToClassList("ubm-theme-light");
            rootVisualElement.Add(_root);

            BuildTopbar(_root);
            BuildBanners(_root);
            BuildTabBar(_root);
            BuildTabContent(_root);
            BuildFooter(_root);
            BuildSettingsDrawer(_root);

            SwitchTab(_activeTab);
            ApplyLocalization();
            RefreshLiveState(forceLogRebuild: true);
            TriggerAsyncBlenderPing();
            OnUpdateStateChanged();

            _pollItem = rootVisualElement.schedule.Execute(() =>
            {
                TriggerAsyncBlenderPing();
                RefreshLiveState(false);
            }).Every(1500);
        }

        private void LoadStylesheet()
        {
            StyleSheet uss = AssetDatabase.LoadAssetAtPath<StyleSheet>(PackageUssPath);
            if (uss == null)
            {
                string[] guids = AssetDatabase.FindAssets("UnityBlenderMcpWindow t:StyleSheet");
                if (guids != null && guids.Length > 0)
                    uss = AssetDatabase.LoadAssetAtPath<StyleSheet>(AssetDatabase.GUIDToAssetPath(guids[0]));
            }
            if (uss != null)
                rootVisualElement.styleSheets.Add(uss);
        }

        // =====================================================================
        // 1. TOPBAR
        // =====================================================================
        private void BuildTopbar(VisualElement parent)
        {
            var bar = new VisualElement();
            bar.AddToClassList("topbar");

            _statusDot = new VisualElement();
            _statusDot.AddToClassList("status-dot");
            bar.Add(_statusDot);

            var urlPill = new VisualElement();
            urlPill.AddToClassList("url-pill");

            _urlLabel = new Label(McpHttpServer.EndpointUrl);
            _urlLabel.AddToClassList("url-pill__label");
            urlPill.Add(_urlLabel);

            _urlCopyBtn = new Button(() =>
            {
                EditorGUIUtility.systemCopyBuffer = McpHttpServer.EndpointUrl;
                ShowToast(Localization.T("copied_url"));
            });
            _urlCopyBtn.AddToClassList("url-pill__copy");
            urlPill.Add(_urlCopyBtn);
            bar.Add(urlPill);

            var spacer = new VisualElement();
            spacer.AddToClassList("topbar-spacer");
            bar.Add(spacer);

            _serverSwitch = new VisualElement();
            _serverSwitch.AddToClassList("server-switch");
            var knob = new VisualElement();
            knob.AddToClassList("server-switch__knob");
            _serverSwitch.Add(knob);
            _serverSwitch.RegisterCallback<ClickEvent>(_ => ToggleMcpServer());
            bar.Add(_serverSwitch);

            _serverStatusText = new Label();
            _serverStatusText.AddToClassList("server-status-text");
            bar.Add(_serverStatusText);

            _pipelineBadge = new Label();
            _pipelineBadge.AddToClassList("pill-badge");
            bar.Add(_pipelineBadge);

            _settingsBtn = new Button(() => SetDrawerOpen(!_drawerOpen)) { text = "⚙" };
            _settingsBtn.AddToClassList("icon-btn");
            bar.Add(_settingsBtn);

            parent.Add(bar);
        }

        // =====================================================================
        // 2. UPDATE BANNER & TOAST
        // =====================================================================
        private void BuildBanners(VisualElement parent)
        {
            _updateBanner = new VisualElement();
            _updateBanner.AddToClassList("update-banner");
            _updateBanner.AddToClassList("is-hidden");

            _updateBannerText = new Label();
            _updateBannerText.AddToClassList("update-banner__text");
            _updateBanner.Add(_updateBannerText);

            _updateNowBtn = new Button(() =>
            {
                UpdateChecker.InstallLatestViaUpm();
                ShowToast(Localization.T("update_started"));
            });
            _updateNowBtn.AddToClassList("btn");
            _updateNowBtn.AddToClassList("btn--primary");
            _updateNowBtn.AddToClassList("btn--mini");
            _updateBanner.Add(_updateNowBtn);

            _updateViewBtn = new Button(() => Application.OpenURL(UpdateChecker.RepoUrl));
            _updateViewBtn.AddToClassList("btn");
            _updateViewBtn.AddToClassList("btn--mini");
            _updateBanner.Add(_updateViewBtn);

            var dismissBtn = new Button(() =>
            {
                _updateBannerDismissed = true;
                _updateBanner.AddToClassList("is-hidden");
            }) { text = "×" };
            dismissBtn.AddToClassList("icon-btn");
            _updateBanner.Add(dismissBtn);

            parent.Add(_updateBanner);

            _toastBar = new VisualElement();
            _toastBar.AddToClassList("toast-bar");
            _toastBar.AddToClassList("is-hidden");
            _toastLabel = new Label();
            _toastLabel.AddToClassList("toast-bar__text");
            _toastBar.Add(_toastLabel);
            var toastCloseBtn = new Button(() => _toastBar.AddToClassList("is-hidden")) { text = "×" };
            toastCloseBtn.AddToClassList("icon-btn");
            _toastBar.Add(toastCloseBtn);
            parent.Add(_toastBar);
        }

        // =====================================================================
        // 3. TAB BAR
        // =====================================================================
        private void BuildTabBar(VisualElement parent)
        {
            var bar = new VisualElement();
            bar.AddToClassList("tab-bar");

            for (int i = 0; i < 4; i++)
            {
                int idx = i;
                var wrap = new VisualElement();
                wrap.AddToClassList("tab-wrap");

                var btn = new Button(() => SwitchTab(idx));
                btn.AddToClassList("tab-btn");
                _tabBtns[i] = btn;
                wrap.Add(btn);

                var underline = new VisualElement();
                underline.AddToClassList("tab-underline");
                _tabUnderlines[i] = underline;
                wrap.Add(underline);

                bar.Add(wrap);
            }

            parent.Add(bar);
        }

        // =====================================================================
        // 4. TAB CONTENT
        // =====================================================================
        private void BuildTabContent(VisualElement parent)
        {
            var container = new VisualElement();
            container.AddToClassList("tab-content");

            _tabPanes[0] = BuildWorkspaceTab();
            _tabPanes[1] = BuildAiConfigTab();
            _tabPanes[2] = BuildToolsTab();
            _tabPanes[3] = BuildLogsTab();

            for (int i = 0; i < 4; i++)
                container.Add(_tabPanes[i]);

            parent.Add(container);
        }

        private VisualElement BuildWorkspaceTab()
        {
            var scroll = new ScrollView(ScrollViewMode.Vertical);
            scroll.AddToClassList("tab-pane");

            var row = new VisualElement();
            row.AddToClassList("cards-row");

            // Card 1: Unity MCP Service
            var unityCard = new VisualElement();
            unityCard.AddToClassList("card");
            unityCard.AddToClassList("card--half");

            var uHead = new VisualElement();
            uHead.AddToClassList("card__header");
            _cardUnityTitle = new Label();
            _cardUnityTitle.AddToClassList("card__title");
            uHead.Add(_cardUnityTitle);
            unityCard.Add(uHead);

            _cardUnitySub = new Label();
            _cardUnitySub.AddToClassList("card__sub");
            unityCard.Add(_cardUnitySub);

            unityCard.Add(CreateKvRow(out _kvProjectKey, out _kvProjectVal, boldVal: true));
            unityCard.Add(CreateKvRow(out _kvUnityKey, out _kvUnityVal));
            unityCard.Add(CreateKvRow(out _kvPipeKey, out _kvPipeVal));
            unityCard.Add(CreateKvRow(out _kvPortKey, out _kvPortVal));
            row.Add(unityCard);

            // Card 2: Headless Blender Engine
            var blenderCard = new VisualElement();
            blenderCard.AddToClassList("card");
            blenderCard.AddToClassList("card--half");

            var bHead = new VisualElement();
            bHead.AddToClassList("card__header");
            _cardBlenderTitle = new Label();
            _cardBlenderTitle.AddToClassList("card__title");
            bHead.Add(_cardBlenderTitle);

            _blenderBadge = new Label();
            _blenderBadge.AddToClassList("pill-badge");
            bHead.Add(_blenderBadge);
            blenderCard.Add(bHead);

            _cardBlenderSub = new Label();
            _cardBlenderSub.AddToClassList("card__sub");
            blenderCard.Add(_cardBlenderSub);

            blenderCard.Add(CreateKvRow(out _kvBlenderStateKey, out _kvBlenderStateVal, boldVal: true));
            blenderCard.Add(CreateKvRow(out _kvBlenderVerKey, out _kvBlenderVerVal));
            blenderCard.Add(CreateKvRow(out _kvBlenderExeKey, out _kvBlenderExeVal));

            var bBtns = new VisualElement();
            bBtns.AddToClassList("btn-row");

            _warmupBlenderBtn = new Button(() =>
            {
                if (_isStartingBlender) return;
                _isStartingBlender = true;
                bool wasRunning = _blenderRunningCached;
                _warmupBlenderBtn.SetEnabled(false);
                _warmupBlenderBtn.text = Localization.T("msg_starting");

                ThreadPool.QueueUserWorkItem(state =>
                {
                    bool ok = wasRunning
                        ? BlenderProcessManager.RestartDaemon(out string err)
                        : BlenderProcessManager.StartDaemon(out err);
                    _blenderRunningCached = ok || BlenderProcessManager.PingDaemon(400, out _);
                    MainThreadDispatcher.Enqueue(() =>
                    {
                        _isStartingBlender = false;
                        _warmupBlenderBtn?.SetEnabled(true);
                        RefreshLiveState(true);
                        ShowToast(ok
                            ? $"Blender {BlenderProcessManager.LastBlenderVersion} Ready"
                            : SummarizeError(err), isError: !ok);
                    });
                });
            });
            _warmupBlenderBtn.AddToClassList("btn");
            _warmupBlenderBtn.AddToClassList("btn--primary");
            bBtns.Add(_warmupBlenderBtn);

            _stopBlenderBtn = new Button(() =>
            {
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    BlenderProcessManager.StopDaemon();
                    _blenderRunningCached = false;
                    MainThreadDispatcher.Enqueue(() =>
                    {
                        RefreshLiveState(true);
                        ShowToast(Localization.T("btn_stop_blender"));
                    });
                });
            });
            _stopBlenderBtn.AddToClassList("btn");
            _stopBlenderBtn.AddToClassList("btn--danger");
            bBtns.Add(_stopBlenderBtn);

            _openGuiBtn = new Button(() =>
            {
                bool ok = BlenderProcessManager.OpenInBlenderGui(null, out string msg);
                ShowToast(msg, isError: !ok);
            });
            _openGuiBtn.AddToClassList("btn");
            bBtns.Add(_openGuiBtn);

            _workspaceDownloadBlenderBtn = new Button(() => Application.OpenURL(BlenderDownloadUrl));
            _workspaceDownloadBlenderBtn.AddToClassList("btn");
            _workspaceDownloadBlenderBtn.AddToClassList("btn--success");
            _workspaceDownloadBlenderBtn.AddToClassList("is-hidden");
            bBtns.Add(_workspaceDownloadBlenderBtn);

            blenderCard.Add(bBtns);
            row.Add(blenderCard);
            scroll.Add(row);

            // Card 3: Quick Actions
            var quickCard = new VisualElement();
            quickCard.AddToClassList("card");

            _cardQuickTitle = new Label();
            _cardQuickTitle.AddToClassList("card__title");
            quickCard.Add(_cardQuickTitle);

            _cardQuickSub = new Label();
            _cardQuickSub.AddToClassList("card__sub");
            quickCard.Add(_cardQuickSub);

            var qBtns = new VisualElement();
            qBtns.AddToClassList("btn-row");

            _resetSceneBtn = new Button(() =>
            {
                _resetSceneBtn.SetEnabled(false);
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    string errMsg = null;
                    try { BlenderProcessManager.CallRpc("reset_scene"); }
                    catch (Exception ex) { errMsg = ex.Message; }
                    MainThreadDispatcher.Enqueue(() =>
                    {
                        _resetSceneBtn?.SetEnabled(true);
                        if (errMsg == null) ShowToast(Localization.T("msg_scene_reset"));
                        else ShowToast(SummarizeError(errMsg), isError: true);
                    });
                });
            });
            _resetSceneBtn.AddToClassList("btn");
            qBtns.Add(_resetSceneBtn);

            _renderPreviewBtn = new Button(() =>
            {
                if (_isRenderingPreview) return;
                _isRenderingPreview = true;
                _renderPreviewBtn.SetEnabled(false);
                _renderPreviewBtn.text = Localization.T("msg_rendering");

                string outPath = Path.Combine(
                    UnityBlenderMcpSettings.GetBlenderWorkspaceDir(),
                    "Previews",
                    $"preview_{DateTime.Now:yyyyMMdd_HHmmss}.png");

                var curSettings = UnityBlenderMcpSettings.Instance;
                int previewRes = curSettings.previewResolution;
                int previewSamples = curSettings.previewSamples;
                int timeoutMs = curSettings.GetToolTimeoutMs();

                ThreadPool.QueueUserWorkItem(_ =>
                {
                    string savedPath = null;
                    string errMsg = null;
                    try
                    {
                        var res = BlenderProcessManager.CallRpc(
                            "render_preview",
                            new Dictionary<string, object>
                            {
                                ["output_path"] = outPath,
                                ["width"] = previewRes,
                                ["height"] = previewRes,
                                ["samples"] = previewSamples
                            },
                            timeoutMs: timeoutMs);
                        savedPath = MiniJson.GetString(res, "preview_path", outPath);
                    }
                    catch (Exception ex)
                    {
                        errMsg = ex.Message;
                    }

                    MainThreadDispatcher.Enqueue(() =>
                    {
                        _isRenderingPreview = false;
                        if (_renderPreviewBtn != null)
                        {
                            _renderPreviewBtn.SetEnabled(true);
                            _renderPreviewBtn.text = Localization.T("btn_render_preview");
                        }

                        if (errMsg != null)
                        {
                            string friendly = errMsg.IndexOf("EMPTY_SCENE", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                              errMsg.IndexOf("No mesh objects", StringComparison.OrdinalIgnoreCase) >= 0
                                ? Localization.T("msg_preview_empty")
                                : SummarizeError(errMsg);
                            ShowToast(friendly, isError: true);
                            return;
                        }

                        if (!string.IsNullOrEmpty(savedPath) && File.Exists(savedPath))
                        {
                            DisplayPreviewImage(savedPath);
                            ShowToast(Localization.Tf("msg_preview_rendered", Path.GetFileName(savedPath)));
                        }
                    });
                });
            });
            _renderPreviewBtn.AddToClassList("btn");
            qBtns.Add(_renderPreviewBtn);

            _openOutputBtn = new Button(() =>
            {
                var s = UnityBlenderMcpSettings.Instance;
                string folder = UnityBlenderMcpSettings.NormalizeOutputFolder(s.defaultOutputFolder);
                if (!string.Equals(folder, s.defaultOutputFolder, StringComparison.Ordinal))
                {
                    s.defaultOutputFolder = folder;
                    s.Save();
                }
                MaterialPipelineBuilder.EnsureAssetFolderExists(folder);
                var obj = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(folder);
                if (obj != null) EditorGUIUtility.PingObject(obj);
                EditorUtility.RevealInFinder(Path.GetFullPath(folder));
            });
            _openOutputBtn.AddToClassList("btn");
            qBtns.Add(_openOutputBtn);

            _refreshAssetsBtn = new Button(() =>
            {
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
                ShowToast(Localization.T("msg_assets_refreshed"));
            });
            _refreshAssetsBtn.AddToClassList("btn");
            qBtns.Add(_refreshAssetsBtn);

            quickCard.Add(qBtns);
            scroll.Add(quickCard);

            // Card 4: Inline Headless Preview Card (hidden until a preview is rendered)
            _previewCard = new VisualElement();
            _previewCard.AddToClassList("card");
            _previewCard.AddToClassList("is-hidden");

            var pvHead = new VisualElement();
            pvHead.AddToClassList("card__header");
            _cardPreviewTitle = new Label();
            _cardPreviewTitle.AddToClassList("card__title");
            pvHead.Add(_cardPreviewTitle);

            _revealPreviewBtn = new Button(() =>
            {
                if (!string.IsNullOrEmpty(_lastPreviewFilePath) && File.Exists(_lastPreviewFilePath))
                    EditorUtility.RevealInFinder(Path.GetFullPath(_lastPreviewFilePath));
            });
            _revealPreviewBtn.AddToClassList("btn");
            _revealPreviewBtn.AddToClassList("btn--mini");
            pvHead.Add(_revealPreviewBtn);
            _previewCard.Add(pvHead);

            _previewImage = new Image { scaleMode = ScaleMode.ScaleToFit };
            _previewImage.AddToClassList("preview-image");
            _previewCard.Add(_previewImage);
            scroll.Add(_previewCard);

            return scroll;
        }

        private VisualElement BuildAiConfigTab()
        {
            var scroll = new ScrollView(ScrollViewMode.Vertical);
            scroll.AddToClassList("tab-pane");

            var cardsRow = new VisualElement();
            cardsRow.AddToClassList("cards-row");

            // Card A: Streamable HTTP
            var httpCard = new VisualElement();
            httpCard.AddToClassList("card");
            httpCard.AddToClassList("card--half");

            var hHead = new VisualElement();
            hHead.AddToClassList("card__header");
            _aiHttpTitle = new Label();
            _aiHttpTitle.AddToClassList("card__title");
            hHead.Add(_aiHttpTitle);
            _aiHttpBadge = new Label();
            _aiHttpBadge.AddToClassList("pill-badge");
            _aiHttpBadge.AddToClassList("pill-badge--success");
            hHead.Add(_aiHttpBadge);
            httpCard.Add(hHead);

            _aiHttpDesc = new Label();
            _aiHttpDesc.AddToClassList("card__sub");
            httpCard.Add(_aiHttpDesc);

            var hBtns = new VisualElement();
            hBtns.AddToClassList("btn-row");
            _aiHttpCopyBtn = new Button(() =>
            {
                _configPreviewMode = 0;
                RefreshConfigPreview();
                EditorGUIUtility.systemCopyBuffer = BuildHttpMcpConfigJson();
                ShowToast(Localization.T("copied_http_cfg"));
            });
            _aiHttpCopyBtn.AddToClassList("btn");
            _aiHttpCopyBtn.AddToClassList("btn--primary");
            hBtns.Add(_aiHttpCopyBtn);

            _aiWriteMcpBtn = new Button(() =>
            {
                string target = Path.Combine(UnityBlenderMcpSettings.ProjectRootPath, ".mcp.json");
                File.WriteAllText(target, BuildHttpMcpConfigJson(), Encoding.UTF8);
                ShowToast(Localization.T("wrote_mcp_json"));
            });
            _aiWriteMcpBtn.AddToClassList("btn");
            hBtns.Add(_aiWriteMcpBtn);
            httpCard.Add(hBtns);
            cardsRow.Add(httpCard);

            // Card B: Stdio Multi-Project Bridge
            var stdioCard = new VisualElement();
            stdioCard.AddToClassList("card");
            stdioCard.AddToClassList("card--half");

            var sHead = new VisualElement();
            sHead.AddToClassList("card__header");
            _aiStdioTitle = new Label();
            _aiStdioTitle.AddToClassList("card__title");
            sHead.Add(_aiStdioTitle);
            _aiStdioBadge = new Label();
            _aiStdioBadge.AddToClassList("pill-badge");
            sHead.Add(_aiStdioBadge);
            stdioCard.Add(sHead);

            _aiStdioDesc = new Label();
            _aiStdioDesc.AddToClassList("card__sub");
            stdioCard.Add(_aiStdioDesc);

            var sBtns = new VisualElement();
            sBtns.AddToClassList("btn-row");
            _aiStdioCopyBtn = new Button(() =>
            {
                _configPreviewMode = 2;
                RefreshConfigPreview();
                EditorGUIUtility.systemCopyBuffer = BuildStdioMcpConfigJson(pinProject: false);
                ShowToast(Localization.T("copied_stdio_cfg"));
            });
            _aiStdioCopyBtn.AddToClassList("btn");
            _aiStdioCopyBtn.AddToClassList("btn--primary");
            sBtns.Add(_aiStdioCopyBtn);

            _aiCopyScriptBtn = new Button(() =>
            {
                string script = Path.Combine(UnityBlenderMcpSettings.GetPythonScriptsDir(), "mcp_server.py");
                EditorGUIUtility.systemCopyBuffer = script;
                ShowToast(Localization.T("copied_script_path"));
            });
            _aiCopyScriptBtn.AddToClassList("btn");
            sBtns.Add(_aiCopyScriptBtn);
            stdioCard.Add(sBtns);
            cardsRow.Add(stdioCard);

            scroll.Add(cardsRow);

            // Config JSON Live Preview Card
            var previewCard = new VisualElement();
            previewCard.AddToClassList("card");

            var pHead = new VisualElement();
            pHead.AddToClassList("card__header");
            _aiPreviewTitle = new Label();
            _aiPreviewTitle.AddToClassList("card__title");
            pHead.Add(_aiPreviewTitle);

            _previewModeHttpBtn = new Button(() => { _configPreviewMode = 0; RefreshConfigPreview(); });
            _previewModeHttpBtn.AddToClassList("btn");
            _previewModeHttpBtn.AddToClassList("btn--mini");
            pHead.Add(_previewModeHttpBtn);

            _previewModeStdioBtn = new Button(() => { _configPreviewMode = 1; RefreshConfigPreview(); });
            _previewModeStdioBtn.AddToClassList("btn");
            _previewModeStdioBtn.AddToClassList("btn--mini");
            pHead.Add(_previewModeStdioBtn);

            _previewModeGlobalBtn = new Button(() => { _configPreviewMode = 2; RefreshConfigPreview(); });
            _previewModeGlobalBtn.AddToClassList("btn");
            _previewModeGlobalBtn.AddToClassList("btn--mini");
            pHead.Add(_previewModeGlobalBtn);

            _previewCopyBtn = new Button(() =>
            {
                EditorGUIUtility.systemCopyBuffer = _codePreviewField.value;
                ShowToast(Localization.T(_configPreviewMode == 0 ? "copied_http_cfg" : "copied_stdio_cfg"));
            });
            _previewCopyBtn.AddToClassList("btn");
            _previewCopyBtn.AddToClassList("btn--primary");
            _previewCopyBtn.AddToClassList("btn--mini");
            pHead.Add(_previewCopyBtn);

            previewCard.Add(pHead);

            _codePreviewField = new TextField { multiline = true, isReadOnly = true };
            _codePreviewField.AddToClassList("code-box");
            previewCard.Add(_codePreviewField);
            scroll.Add(previewCard);

            // Example Prompt Card
            var promptCard = new VisualElement();
            promptCard.AddToClassList("card");

            var prHead = new VisualElement();
            prHead.AddToClassList("card__header");
            _aiPromptTitle = new Label();
            _aiPromptTitle.AddToClassList("card__title");
            prHead.Add(_aiPromptTitle);

            _aiPromptCopyBtn = new Button(() =>
            {
                EditorGUIUtility.systemCopyBuffer = _aiPromptBody.text.Trim('「', '」', '"');
                ShowToast(Localization.T("btn_copy") + " OK");
            });
            _aiPromptCopyBtn.AddToClassList("btn");
            _aiPromptCopyBtn.AddToClassList("btn--mini");
            prHead.Add(_aiPromptCopyBtn);
            promptCard.Add(prHead);

            _aiPromptBody = new Label();
            _aiPromptBody.AddToClassList("prompt-box");
            promptCard.Add(_aiPromptBody);
            scroll.Add(promptCard);

            RefreshConfigPreview();
            return scroll;
        }

        private VisualElement BuildToolsTab()
        {
            var pane = new VisualElement();
            pane.AddToClassList("tab-pane");

            var searchRow = new VisualElement();
            searchRow.AddToClassList("search-bar");

            var searchWrap = new VisualElement();
            searchWrap.AddToClassList("search-wrap");
            _toolsSearchField = new TextField();
            _toolsSearchField.AddToClassList("search-input");
            _toolsSearchPlaceholder = new Label();
            _toolsSearchPlaceholder.AddToClassList("search-placeholder");
            _toolsSearchPlaceholder.pickingMode = PickingMode.Ignore;
            _toolsSearchField.RegisterValueChangedCallback(e =>
            {
                _toolsSearchPlaceholder.EnableInClassList("is-hidden", !string.IsNullOrEmpty(e.newValue));
                RebuildToolsList();
            });
            searchWrap.Add(_toolsSearchField);
            searchWrap.Add(_toolsSearchPlaceholder);
            searchRow.Add(searchWrap);

            _toolsCountLabel = new Label();
            _toolsCountLabel.AddToClassList("pill-badge");
            searchRow.Add(_toolsCountLabel);
            pane.Add(searchRow);

            _toolsListScroll = new ScrollView(ScrollViewMode.Vertical);
            _toolsListScroll.style.flexGrow = 1;
            pane.Add(_toolsListScroll);

            RebuildToolsList();
            return pane;
        }

        private VisualElement BuildLogsTab()
        {
            var pane = new VisualElement();
            pane.AddToClassList("tab-pane");

            var bar = new VisualElement();
            bar.AddToClassList("search-bar");

            var searchWrap = new VisualElement();
            searchWrap.AddToClassList("search-wrap");
            _logsSearchField = new TextField();
            _logsSearchField.AddToClassList("search-input");
            _logsSearchPlaceholder = new Label();
            _logsSearchPlaceholder.AddToClassList("search-placeholder");
            _logsSearchPlaceholder.pickingMode = PickingMode.Ignore;
            _logsSearchField.RegisterValueChangedCallback(e =>
            {
                _logsSearchPlaceholder.EnableInClassList("is-hidden", !string.IsNullOrEmpty(e.newValue));
                RebuildLogsList(force: true);
            });
            searchWrap.Add(_logsSearchField);
            searchWrap.Add(_logsSearchPlaceholder);
            bar.Add(searchWrap);

            _logsCopyBtn = new Button(() =>
            {
                var lines = McpHttpServer.GetRecentLogsSnapshot();
                EditorGUIUtility.systemCopyBuffer = string.Join("\n", lines);
                ShowToast(Localization.T("copied_logs"));
            });
            _logsCopyBtn.AddToClassList("btn");
            _logsCopyBtn.AddToClassList("btn--mini");
            bar.Add(_logsCopyBtn);

            _logsClearBtn = new Button(() =>
            {
                McpHttpServer.ClearLogs();
                RebuildLogsList(force: true);
            });
            _logsClearBtn.AddToClassList("btn");
            _logsClearBtn.AddToClassList("btn--mini");
            bar.Add(_logsClearBtn);

            pane.Add(bar);

            _logsEmptyLabel = new Label();
            _logsEmptyLabel.AddToClassList("card__sub");
            pane.Add(_logsEmptyLabel);

            _logsListScroll = new ScrollView(ScrollViewMode.Vertical);
            _logsListScroll.style.flexGrow = 1;
            pane.Add(_logsListScroll);

            return pane;
        }

        // =====================================================================
        // 5. FOOTER
        // =====================================================================
        private void BuildFooter(VisualElement parent)
        {
            var footer = new VisualElement();
            footer.AddToClassList("footer");

            _versionTag = new Label($"v{UpdateChecker.CurrentVersion}");
            _versionTag.AddToClassList("version-tag");
            footer.Add(_versionTag);

            _footerUpdateBtn = new Button(() => UpdateChecker.CheckForUpdatesAsync(manual: true));
            _footerUpdateBtn.AddToClassList("btn");
            _footerUpdateBtn.AddToClassList("btn--mini");
            footer.Add(_footerUpdateBtn);

            var statsPill = new VisualElement();
            statsPill.AddToClassList("stats-pill");
            _footerCallsVal = new Label();
            _footerCallsVal.AddToClassList("stats-item");
            _footerOkVal = new Label();
            _footerOkVal.AddToClassList("stats-item");
            _footerOkVal.AddToClassList("stats-item--ok");
            _footerBlenderVal = new Label();
            _footerBlenderVal.AddToClassList("stats-item");
            statsPill.Add(_footerCallsVal);
            statsPill.Add(_footerOkVal);
            statsPill.Add(_footerBlenderVal);
            footer.Add(statsPill);

            var spacer = new VisualElement();
            spacer.AddToClassList("topbar-spacer");
            footer.Add(spacer);

            // Segmented Language Switcher [ 中文 | EN ]
            var langSeg = new VisualElement();
            langSeg.AddToClassList("lang-segment");
            _langZhBtn = new Button(() => Localization.SetLanguage(UiLanguage.ZhCn)) { text = "中文" };
            _langZhBtn.AddToClassList("lang-segment__btn");
            _langEnBtn = new Button(() => Localization.SetLanguage(UiLanguage.EnUs)) { text = "EN" };
            _langEnBtn.AddToClassList("lang-segment__btn");
            langSeg.Add(_langZhBtn);
            langSeg.Add(_langEnBtn);
            footer.Add(langSeg);

            _githubBtn = new Button(() => Application.OpenURL(UpdateChecker.RepoUrl)) { text = "GitHub ↗" };
            _githubBtn.AddToClassList("btn");
            _githubBtn.AddToClassList("btn--mini");
            footer.Add(_githubBtn);

            parent.Add(footer);
        }

        // =====================================================================
        // 6. SLIDE-IN SETTINGS DRAWER
        // =====================================================================
        private void BuildSettingsDrawer(VisualElement parent)
        {
            var settings = UnityBlenderMcpSettings.Instance;

            _drawerMask = new VisualElement();
            _drawerMask.AddToClassList("drawer-mask");
            _drawerMask.AddToClassList("is-hidden");
            _drawerMask.RegisterCallback<ClickEvent>(_ => SetDrawerOpen(false));
            parent.Add(_drawerMask);

            _drawer = new VisualElement();
            _drawer.AddToClassList("drawer");
            _drawer.AddToClassList("is-hidden");

            var head = new VisualElement();
            head.AddToClassList("drawer__header");
            _drawerTitle = new Label();
            _drawerTitle.AddToClassList("drawer__title");
            head.Add(_drawerTitle);

            var closeBtn = new Button(() => SetDrawerOpen(false)) { text = "✕" };
            closeBtn.AddToClassList("icon-btn");
            head.Add(closeBtn);
            _drawer.Add(head);

            var body = new ScrollView(ScrollViewMode.Vertical);
            body.AddToClassList("drawer__body");

            // Section 1: Server & Network
            _secServer = new Label();
            _secServer.AddToClassList("drawer__section");
            body.Add(_secServer);

            _togAutoStartMcp = new Toggle { value = settings.autoStartMcpServer };
            _togAutoStartMcp.RegisterValueChangedCallback(e => { settings.autoStartMcpServer = e.newValue; settings.Save(); });
            body.Add(_togAutoStartMcp);

            _fieldMcpPort = new IntegerField { value = settings.mcpPort };
            _fieldMcpPort.RegisterValueChangedCallback(e => { settings.mcpPort = Math.Max(1024, Math.Min(65535, e.newValue)); settings.Save(); });
            body.Add(_fieldMcpPort);

            _togAutoFallbackPort = new Toggle { value = settings.autoFallbackPort };
            _togAutoFallbackPort.RegisterValueChangedCallback(e => { settings.autoFallbackPort = e.newValue; settings.Save(); });
            body.Add(_togAutoFallbackPort);

            _fieldToolTimeout = new IntegerField { value = settings.toolTimeoutSeconds };
            _fieldToolTimeout.RegisterValueChangedCallback(e => { settings.toolTimeoutSeconds = Math.Max(0, e.newValue); settings.Save(); });
            body.Add(_fieldToolTimeout);

            _togKeepAliveUnfocused = new Toggle { value = settings.keepAliveWhenUnfocused };
            _togKeepAliveUnfocused.RegisterValueChangedCallback(e => { settings.keepAliveWhenUnfocused = e.newValue; settings.Save(); });
            body.Add(_togKeepAliveUnfocused);

            _btnApplyPorts = new Button(() =>
            {
                McpHttpServer.Stop(false);
                bool ok = McpHttpServer.Start();
                RefreshLiveState(true);
                RefreshConfigPreview();
                ShowToast(
                    ok ? Localization.Tf("msg_server_restarted", McpHttpServer.EndpointUrl) : SummarizeError(McpHttpServer.LastError),
                    isError: !ok);
            });
            _btnApplyPorts.AddToClassList("btn");
            _btnApplyPorts.AddToClassList("btn--primary");
            body.Add(_btnApplyPorts);

            // Section 2: Headless Blender Engine
            _secBlender = new Label();
            _secBlender.AddToClassList("drawer__section");
            body.Add(_secBlender);

            _togAutoStartBlender = new Toggle { value = settings.autoStartBlenderOnDemand };
            _togAutoStartBlender.RegisterValueChangedCallback(e => { settings.autoStartBlenderOnDemand = e.newValue; settings.Save(); });
            body.Add(_togAutoStartBlender);

            _fieldBlenderPort = new IntegerField { value = settings.blenderDaemonPort };
            _fieldBlenderPort.RegisterValueChangedCallback(e => { settings.blenderDaemonPort = Math.Max(1024, Math.Min(65535, e.newValue)); settings.Save(); });
            body.Add(_fieldBlenderPort);

            _fieldBlenderExe = new TextField { value = settings.blenderExecutablePath ?? "" };
            _fieldBlenderExe.RegisterValueChangedCallback(e => { settings.blenderExecutablePath = e.newValue; settings.Save(); RefreshLiveState(false); });
            body.Add(_fieldBlenderExe);

            var blenderBtnRow = new VisualElement();
            blenderBtnRow.AddToClassList("btn-row");

            _btnBrowseBlender = new Button(() =>
            {
                string picked = EditorUtility.OpenFilePanel("Select Blender Executable", "", "");
                if (!string.IsNullOrEmpty(picked))
                {
                    settings.blenderExecutablePath = picked;
                    settings.Save();
                    _fieldBlenderExe.SetValueWithoutNotify(picked);
                    RefreshLiveState(false);
                }
            });
            _btnBrowseBlender.AddToClassList("btn");
            _btnBrowseBlender.AddToClassList("btn--mini");
            blenderBtnRow.Add(_btnBrowseBlender);

            _btnRescanBlender = new Button(() =>
            {
                string found = BlenderLocator.ResolveBlenderPath("");
                if (!string.IsNullOrEmpty(found))
                {
                    settings.blenderExecutablePath = found;
                    settings.Save();
                    _fieldBlenderExe.SetValueWithoutNotify(found);
                    RefreshLiveState(false);
                    ShowToast(Localization.Tf("msg_blender_found", found));
                }
                else
                {
                    ShowToast(Localization.T("msg_blender_not_found"), isError: true);
                }
            });
            _btnRescanBlender.AddToClassList("btn");
            _btnRescanBlender.AddToClassList("btn--mini");
            blenderBtnRow.Add(_btnRescanBlender);

            _btnDrawerDownloadBlender = new Button(() => Application.OpenURL(BlenderDownloadUrl));
            _btnDrawerDownloadBlender.AddToClassList("btn");
            _btnDrawerDownloadBlender.AddToClassList("btn--success");
            _btnDrawerDownloadBlender.AddToClassList("btn--mini");
            blenderBtnRow.Add(_btnDrawerDownloadBlender);
            body.Add(blenderBtnRow);

            var previewResChoices = new List<string> { "512", "768", "1024" };
            string curPrevRes = previewResChoices.Contains(settings.previewResolution.ToString()) ? settings.previewResolution.ToString() : "768";
            _popupPreviewRes = new DropdownField(previewResChoices, curPrevRes);
            _popupPreviewRes.RegisterValueChangedCallback(e =>
            {
                if (int.TryParse(e.newValue, out int v)) { settings.previewResolution = v; settings.Save(); }
            });
            body.Add(_popupPreviewRes);

            var previewSampleChoices = new List<string> { "16", "24", "48" };
            string curPrevSamp = previewSampleChoices.Contains(settings.previewSamples.ToString()) ? settings.previewSamples.ToString() : "24";
            _popupPreviewSamples = new DropdownField(previewSampleChoices, curPrevSamp);
            _popupPreviewSamples.RegisterValueChangedCallback(e =>
            {
                if (int.TryParse(e.newValue, out int v)) { settings.previewSamples = v; settings.Save(); }
            });
            body.Add(_popupPreviewSamples);

            // Section 3: Output & Auto-Assembly Pipeline
            _secPipeline = new Label();
            _secPipeline.AddToClassList("drawer__section");
            body.Add(_secPipeline);

            _fieldOutputFolder = new TextField { value = settings.defaultOutputFolder };
            _fieldOutputFolder.RegisterValueChangedCallback(e =>
            {
                settings.defaultOutputFolder = e.newValue;
                settings.Save();
            });
            body.Add(_fieldOutputFolder);

            _btnChooseOutputFolder = new Button(() => ChooseOutputFolderFromDisk(settings));
            _btnChooseOutputFolder.AddToClassList("btn");
            _btnChooseOutputFolder.AddToClassList("btn--mini");
            body.Add(_btnChooseOutputFolder);

            var colliderChoices = new List<string> { "none", "box", "capsule", "mesh" };
            string curCollider = colliderChoices.Contains((settings.defaultColliderType ?? "").ToLowerInvariant())
                ? settings.defaultColliderType.ToLowerInvariant()
                : "none";
            _popupCollider = new DropdownField(colliderChoices, curCollider);
            _popupCollider.RegisterValueChangedCallback(e => { settings.defaultColliderType = e.newValue; settings.Save(); });
            body.Add(_popupCollider);

            var rigChoices = new List<string> { "auto", "none", "generic", "humanoid" };
            string curRig = rigChoices.Contains((settings.defaultRigType ?? "").ToLowerInvariant())
                ? settings.defaultRigType.ToLowerInvariant()
                : "auto";
            _popupRig = new DropdownField(rigChoices, curRig);
            _popupRig.RegisterValueChangedCallback(e => { settings.defaultRigType = e.newValue; settings.Save(); });
            body.Add(_popupRig);

            _togAutoUv = new Toggle { value = settings.autoUvMissing };
            _togAutoUv.RegisterValueChangedCallback(e => { settings.autoUvMissing = e.newValue; settings.Save(); });
            body.Add(_togAutoUv);

            _togBakeProc = new Toggle { value = settings.autoBakeProceduralTextures };
            _togBakeProc.RegisterValueChangedCallback(e => { settings.autoBakeProceduralTextures = e.newValue; settings.Save(); });
            body.Add(_togBakeProc);

            var bakeChoices = new List<string> { "512", "1024", "2048", "4096" };
            string currentBakeStr = settings.defaultBakeResolution.ToString();
            if (!bakeChoices.Contains(currentBakeStr)) currentBakeStr = "1024";
            _popupBakeRes = new DropdownField(bakeChoices, currentBakeStr);
            _popupBakeRes.RegisterValueChangedCallback(e =>
            {
                if (int.TryParse(e.newValue, out int res))
                {
                    settings.defaultBakeResolution = res;
                    settings.Save();
                }
            });
            body.Add(_popupBakeRes);

            _togAutoAnim = new Toggle { value = settings.autoBuildAnimator };
            _togAutoAnim.RegisterValueChangedCallback(e => { settings.autoBuildAnimator = e.newValue; settings.Save(); });
            body.Add(_togAutoAnim);

            _togAutoPrefab = new Toggle { value = settings.autoCreatePrefab };
            _togAutoPrefab.RegisterValueChangedCallback(e => { settings.autoCreatePrefab = e.newValue; settings.Save(); });
            body.Add(_togAutoPrefab);

            _togAutoSpawn = new Toggle { value = settings.autoSpawnInScene };
            _togAutoSpawn.RegisterValueChangedCallback(e => { settings.autoSpawnInScene = e.newValue; settings.Save(); });
            body.Add(_togAutoSpawn);

            _togReuseInstance = new Toggle { value = settings.reuseExistingSceneInstance };
            _togReuseInstance.RegisterValueChangedCallback(e => { settings.reuseExistingSceneInstance = e.newValue; settings.Save(); });
            body.Add(_togReuseInstance);

            _togKeepBlend = new Toggle { value = settings.keepBlendSourceBackup };
            _togKeepBlend.RegisterValueChangedCallback(e => { settings.keepBlendSourceBackup = e.newValue; settings.Save(); });
            body.Add(_togKeepBlend);

            // Section 4: AI Guardrails & High-Poly Controls
            _secGuardrails = new Label();
            _secGuardrails.AddToClassList("drawer__section");
            body.Add(_secGuardrails);

            _fieldMaxPolyWarn = new IntegerField { value = settings.maxPolycountWarning };
            _fieldMaxPolyWarn.RegisterValueChangedCallback(e => { settings.maxPolycountWarning = Math.Max(0, e.newValue); settings.Save(); });
            body.Add(_fieldMaxPolyWarn);

            _togAutoDecimate = new Toggle { value = settings.autoDecimateOverBudget };
            _togAutoDecimate.RegisterValueChangedCallback(e => { settings.autoDecimateOverBudget = e.newValue; settings.Save(); });
            body.Add(_togAutoDecimate);

            _togProtectMats = new Toggle { value = settings.protectExistingMaterials };
            _togProtectMats.RegisterValueChangedCallback(e => { settings.protectExistingMaterials = e.newValue; settings.Save(); });
            body.Add(_togProtectMats);

            _togAllowPython = new Toggle { value = settings.allowArbitraryPython };
            _togAllowPython.RegisterValueChangedCallback(e => { settings.allowArbitraryPython = e.newValue; settings.Save(); });
            body.Add(_togAllowPython);

            _togRestrictOutput = new Toggle { value = settings.restrictOutputToRoot };
            _togRestrictOutput.RegisterValueChangedCallback(e => { settings.restrictOutputToRoot = e.newValue; settings.Save(); });
            body.Add(_togRestrictOutput);

            _togVerbose = new Toggle { value = settings.verboseLogging };
            _togVerbose.RegisterValueChangedCallback(e => { settings.verboseLogging = e.newValue; settings.Save(); });
            body.Add(_togVerbose);

            // Section 5: Updates
            _secUpdate = new Label();
            _secUpdate.AddToClassList("drawer__section");
            body.Add(_secUpdate);

            _togAutoCheckUpdate = new Toggle { value = settings.autoCheckUpdatesOnStartup };
            _togAutoCheckUpdate.RegisterValueChangedCallback(e => { settings.autoCheckUpdatesOnStartup = e.newValue; settings.Save(); });
            body.Add(_togAutoCheckUpdate);

            _drawerUpdateStatusLabel = new Label();
            _drawerUpdateStatusLabel.AddToClassList("card__sub");
            body.Add(_drawerUpdateStatusLabel);

            var footerDrawerBtns = new VisualElement();
            footerDrawerBtns.AddToClassList("btn-row");

            _btnDrawerCheckUpdate = new Button(() => UpdateChecker.CheckForUpdatesAsync(manual: true));
            _btnDrawerCheckUpdate.AddToClassList("btn");
            footerDrawerBtns.Add(_btnDrawerCheckUpdate);

            _btnResetDefaults = new Button(() =>
            {
                settings.ResetDefaults();
                SyncDrawerFromSettings();
                ShowToast(Localization.T("msg_defaults_restored"));
            });
            _btnResetDefaults.AddToClassList("btn");
            _btnResetDefaults.AddToClassList("btn--danger");
            footerDrawerBtns.Add(_btnResetDefaults);
            body.Add(footerDrawerBtns);

            _drawer.Add(body);
            parent.Add(_drawer);
        }

        private void ChooseOutputFolderFromDisk(UnityBlenderMcpSettings settings)
        {
            string assetsDisk = Path.GetFullPath(Application.dataPath).Replace('\\', '/').TrimEnd('/');
            string currentFull = Path.GetFullPath(UnityBlenderMcpSettings.NormalizeOutputFolder(settings.defaultOutputFolder));
            string startDir = Directory.Exists(currentFull) ? currentFull : assetsDisk;

            string picked = EditorUtility.OpenFolderPanel(Localization.T("btn_choose_folder"), startDir, "");
            if (string.IsNullOrEmpty(picked)) return;

            string pickedNorm = Path.GetFullPath(picked).Replace('\\', '/').TrimEnd('/');
            if (pickedNorm.Equals(assetsDisk, StringComparison.OrdinalIgnoreCase))
            {
                settings.defaultOutputFolder = "Assets";
            }
            else if (pickedNorm.StartsWith(assetsDisk + "/", StringComparison.OrdinalIgnoreCase))
            {
                settings.defaultOutputFolder = "Assets" + pickedNorm.Substring(assetsDisk.Length);
            }
            else
            {
                ShowToast(Localization.T("msg_folder_outside_assets"), isError: true);
                return;
            }

            settings.Save();
            _fieldOutputFolder?.SetValueWithoutNotify(settings.defaultOutputFolder);
        }

        private void SyncDrawerFromSettings()
        {
            var settings = UnityBlenderMcpSettings.Instance;
            _togAutoStartMcp?.SetValueWithoutNotify(settings.autoStartMcpServer);
            _fieldMcpPort?.SetValueWithoutNotify(settings.mcpPort);
            _togAutoFallbackPort?.SetValueWithoutNotify(settings.autoFallbackPort);
            _fieldToolTimeout?.SetValueWithoutNotify(settings.toolTimeoutSeconds);
            _togKeepAliveUnfocused?.SetValueWithoutNotify(settings.keepAliveWhenUnfocused);

            _togAutoStartBlender?.SetValueWithoutNotify(settings.autoStartBlenderOnDemand);
            _fieldBlenderPort?.SetValueWithoutNotify(settings.blenderDaemonPort);
            _fieldBlenderExe?.SetValueWithoutNotify(settings.blenderExecutablePath ?? "");
            _popupPreviewRes?.SetValueWithoutNotify(settings.previewResolution.ToString());
            _popupPreviewSamples?.SetValueWithoutNotify(settings.previewSamples.ToString());

            _fieldOutputFolder?.SetValueWithoutNotify(UnityBlenderMcpSettings.NormalizeOutputFolder(settings.defaultOutputFolder));
            _popupCollider?.SetValueWithoutNotify((settings.defaultColliderType ?? "none").ToLowerInvariant());
            _popupRig?.SetValueWithoutNotify((settings.defaultRigType ?? "auto").ToLowerInvariant());
            _togAutoUv?.SetValueWithoutNotify(settings.autoUvMissing);
            _togBakeProc?.SetValueWithoutNotify(settings.autoBakeProceduralTextures);
            _popupBakeRes?.SetValueWithoutNotify(settings.defaultBakeResolution.ToString());
            _togAutoAnim?.SetValueWithoutNotify(settings.autoBuildAnimator);
            _togAutoPrefab?.SetValueWithoutNotify(settings.autoCreatePrefab);
            _togAutoSpawn?.SetValueWithoutNotify(settings.autoSpawnInScene);
            _togReuseInstance?.SetValueWithoutNotify(settings.reuseExistingSceneInstance);
            _togKeepBlend?.SetValueWithoutNotify(settings.keepBlendSourceBackup);

            _fieldMaxPolyWarn?.SetValueWithoutNotify(settings.maxPolycountWarning);
            _togAutoDecimate?.SetValueWithoutNotify(settings.autoDecimateOverBudget);
            _togProtectMats?.SetValueWithoutNotify(settings.protectExistingMaterials);
            _togAllowPython?.SetValueWithoutNotify(settings.allowArbitraryPython);
            _togRestrictOutput?.SetValueWithoutNotify(settings.restrictOutputToRoot);
            _togVerbose?.SetValueWithoutNotify(settings.verboseLogging);
            _togAutoCheckUpdate?.SetValueWithoutNotify(settings.autoCheckUpdatesOnStartup);
        }

        // =====================================================================
        // STATE & INTERACTION HELPERS
        // =====================================================================
        private void SwitchTab(int index)
        {
            _activeTab = Math.Max(0, Math.Min(3, index));
            for (int i = 0; i < 4; i++)
            {
                bool active = i == _activeTab;
                _tabBtns[i].EnableInClassList("tab-btn--active", active);
                _tabUnderlines[i].EnableInClassList("tab-underline--active", active);
                _tabPanes[i].EnableInClassList("is-hidden", !active);
            }
            if (_activeTab == 3)
                RebuildLogsList(force: true);
        }

        private void SetDrawerOpen(bool open)
        {
            _drawerOpen = open;
            if (open)
                SyncDrawerFromSettings();
            _drawerMask?.EnableInClassList("is-hidden", !open);
            _drawer?.EnableInClassList("is-hidden", !open);
        }

        private void ToggleMcpServer()
        {
            if (McpHttpServer.IsRunning)
                McpHttpServer.Stop(false);
            else
                McpHttpServer.Start();
            RefreshLiveState(true);
            RefreshConfigPreview();
        }

        private void ShowToast(string message, bool isError = false)
        {
            if (_toastBar == null || _toastLabel == null) return;
            _toastLabel.text = message;
            _toastBar.EnableInClassList("toast-bar--error", isError);
            _toastBar.RemoveFromClassList("is-hidden");

            _toastHideItem?.Pause();
            _toastHideItem = rootVisualElement.schedule.Execute(() =>
            {
                _toastBar?.AddToClassList("is-hidden");
            }).StartingIn(isError ? 6000 : 3200);
        }

        private void DisplayPreviewImage(string pngPath)
        {
            try
            {
                byte[] bytes = File.ReadAllBytes(pngPath);
                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false, false);
                if (!ImageConversion.LoadImage(tex, bytes, false))
                {
                    DestroyImmediate(tex);
                    return;
                }
                if (_previewTexture != null)
                    DestroyImmediate(_previewTexture);
                _previewTexture = tex;
                _lastPreviewFilePath = pngPath;
                if (_previewImage != null)
                    _previewImage.image = _previewTexture;
                _previewCard?.RemoveFromClassList("is-hidden");
            }
            catch
            {
                // Ignore preview decode errors
            }
        }

        private void TriggerAsyncBlenderPing()
        {
            if (Interlocked.CompareExchange(ref _pingInFlight, 1, 0) != 0)
                return;

            ThreadPool.QueueUserWorkItem(state =>
            {
                try
                {
                    bool alive = BlenderProcessManager.PingDaemon(250, out _);
                    bool changed = alive != _blenderRunningCached;
                    _blenderRunningCached = alive;
                    if (changed)
                        MainThreadDispatcher.Enqueue(() => RefreshLiveState(false));
                }
                finally
                {
                    Interlocked.Exchange(ref _pingInFlight, 0);
                }
            });
        }

        private static string SummarizeError(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "Unknown error";
            int nl = raw.IndexOf('\n');
            string firstLine = nl > 0 ? raw.Substring(0, nl).Trim() : raw.Trim();
            return firstLine.Length > 180 ? firstLine.Substring(0, 180) + "..." : firstLine;
        }

        private void OnUpmUpdateFinished(bool success, string detail)
        {
            ShowToast(
                success
                    ? Localization.Tf("msg_upm_updated", detail)
                    : Localization.Tf("msg_upm_failed", detail),
                isError: !success);
        }

        private void OnLanguageChanged()
        {
            titleContent = new GUIContent(Localization.T("window_title"));
            ApplyLocalization();
            RefreshLiveState(false);
            OnUpdateStateChanged();
        }

        private void OnUpdateStateChanged()
        {
            if (_footerUpdateBtn == null) return;
            string current = UpdateChecker.CurrentVersion;
            switch (UpdateChecker.Status)
            {
                case UpdateCheckStatus.Checking:
                    _footerUpdateBtn.text = Localization.T("update_checking");
                    if (_drawerUpdateStatusLabel != null)
                        _drawerUpdateStatusLabel.text = Localization.T("update_checking");
                    break;
                case UpdateCheckStatus.UpdateAvailable:
                    string msg = Localization.Tf("update_available", UpdateChecker.LatestVersion, current);
                    _footerUpdateBtn.text = $"↑ v{UpdateChecker.LatestVersion}";
                    if (_drawerUpdateStatusLabel != null)
                        _drawerUpdateStatusLabel.text = msg;
                    if (!_updateBannerDismissed && _updateBanner != null)
                    {
                        _updateBannerText.text = msg;
                        _updateBanner.RemoveFromClassList("is-hidden");
                    }
                    break;
                case UpdateCheckStatus.UpToDate:
                    string upMsg = Localization.Tf("update_up_to_date", current);
                    _footerUpdateBtn.text = "✓ " + Localization.T("check_update");
                    if (_drawerUpdateStatusLabel != null)
                        _drawerUpdateStatusLabel.text = upMsg;
                    _updateBanner?.AddToClassList("is-hidden");
                    if (UpdateChecker.LastCheckWasManual)
                        ShowToast(upMsg);
                    break;
                case UpdateCheckStatus.Error:
                    string errText = Localization.Tf("update_failed", SummarizeError(UpdateChecker.LastError));
                    _footerUpdateBtn.text = Localization.T("check_update");
                    if (_drawerUpdateStatusLabel != null)
                        _drawerUpdateStatusLabel.text = errText;
                    if (UpdateChecker.LastCheckWasManual)
                        ShowToast(errText, isError: true);
                    break;
                default:
                    _footerUpdateBtn.text = Localization.T("check_update");
                    if (_drawerUpdateStatusLabel != null)
                        _drawerUpdateStatusLabel.text = $"v{current}";
                    break;
            }
        }

        private void ApplyLocalization()
        {
            if (_root == null) return;

            _urlCopyBtn.text = Localization.T("btn_copy");
            _urlCopyBtn.tooltip = Localization.T("copy_url_tooltip");
            _serverSwitch.tooltip = Localization.T("toggle_server_tooltip");
            _settingsBtn.tooltip = Localization.T("settings_tooltip");

            _updateNowBtn.text = Localization.T("update_now");
            _updateViewBtn.text = Localization.T("update_view");

            _tabBtns[0].text = Localization.T("tab_workspace");
            _tabBtns[1].text = Localization.T("tab_ai_config");
            _tabBtns[2].text = Localization.T("tab_tools");
            _tabBtns[3].text = Localization.T("tab_logs");

            // Workspace
            _cardUnityTitle.text = Localization.T("card_unity_title");
            _cardUnitySub.text = Localization.T("card_unity_sub");
            _kvProjectKey.text = Localization.T("label_project");
            _kvUnityKey.text = Localization.T("label_unity_ver");
            _kvPipeKey.text = Localization.T("label_pipeline");
            _kvPortKey.text = Localization.T("label_mcp_port");

            _cardBlenderTitle.text = Localization.T("card_blender_title");
            _cardBlenderSub.text = Localization.T("card_blender_sub");
            _kvBlenderStateKey.text = Localization.T("label_blender_state");
            _kvBlenderVerKey.text = Localization.T("label_blender_ver");
            _kvBlenderExeKey.text = Localization.T("label_blender_exe");
            _stopBlenderBtn.text = Localization.T("btn_stop_blender");
            _openGuiBtn.text = Localization.T("btn_open_gui");
            _workspaceDownloadBlenderBtn.text = Localization.T("btn_download_blender");

            _cardQuickTitle.text = Localization.T("card_quick_title");
            _cardQuickSub.text = Localization.T("card_quick_sub");
            _resetSceneBtn.text = Localization.T("btn_reset_scene");
            if (!_isRenderingPreview)
                _renderPreviewBtn.text = Localization.T("btn_render_preview");
            _openOutputBtn.text = Localization.T("btn_open_output");
            _refreshAssetsBtn.text = Localization.T("btn_refresh_assets");
            _cardPreviewTitle.text = Localization.T("card_preview_title");
            _revealPreviewBtn.text = Localization.T("btn_reveal_file");

            // AI Config
            _aiHttpTitle.text = Localization.T("ai_http_title");
            _aiHttpBadge.text = Localization.T("ai_http_badge");
            _aiHttpDesc.text = Localization.T("ai_http_desc");
            _aiHttpCopyBtn.text = Localization.T("btn_copy_config");
            _aiWriteMcpBtn.text = Localization.T("btn_write_mcp_json");

            _aiStdioTitle.text = Localization.T("ai_stdio_title");
            _aiStdioBadge.text = Localization.T("ai_stdio_badge");
            _aiStdioDesc.text = Localization.T("ai_stdio_desc");
            _aiStdioCopyBtn.text = Localization.T("btn_copy_config");
            _aiCopyScriptBtn.text = Localization.T("btn_copy_script");

            _aiPreviewTitle.text = Localization.T("ai_preview_title");
            _previewModeHttpBtn.text = Localization.T("ai_mode_http");
            _previewModeStdioBtn.text = Localization.T("ai_mode_stdio");
            _previewModeGlobalBtn.text = Localization.T("ai_mode_stdio_global");
            _previewCopyBtn.text = Localization.T("btn_copy");

            _aiPromptTitle.text = Localization.T("ai_prompt_title");
            _aiPromptBody.text = Localization.T("ai_prompt_body");
            _aiPromptCopyBtn.text = Localization.T("btn_copy");

            // Tools & Logs
            _toolsSearchPlaceholder.text = Localization.T("tools_search_placeholder");
            _logsSearchPlaceholder.text = Localization.T("logs_search_placeholder");
            _logsCopyBtn.text = Localization.T("btn_copy_all");
            _logsClearBtn.text = Localization.T("btn_clear");
            _logsEmptyLabel.text = Localization.T("logs_empty");

            // Footer
            _langZhBtn.EnableInClassList("lang-segment__btn--active", Localization.IsChinese);
            _langEnBtn.EnableInClassList("lang-segment__btn--active", !Localization.IsChinese);
            _githubBtn.text = Localization.T("footer_github") + " ↗";

            // Settings Drawer
            _drawerTitle.text = Localization.T("drawer_title");
            _secServer.text = Localization.T("drawer_sec_server");
            _secBlender.text = Localization.T("drawer_sec_blender");
            _secPipeline.text = Localization.T("drawer_sec_pipeline");
            _secGuardrails.text = Localization.T("drawer_sec_guardrails");
            _secUpdate.text = Localization.T("drawer_sec_update");

            _togAutoStartMcp.label = Localization.T("set_auto_start_mcp");
            _fieldMcpPort.label = Localization.T("set_mcp_port");
            _togAutoFallbackPort.label = Localization.T("set_auto_fallback_port");
            _fieldToolTimeout.label = Localization.T("set_tool_timeout");
            _togKeepAliveUnfocused.label = Localization.T("set_keep_alive_unfocused");
            _btnApplyPorts.text = Localization.T("set_apply_restart");

            _togAutoStartBlender.label = Localization.T("set_auto_start_blender");
            _fieldBlenderPort.label = Localization.T("set_blender_port");
            _fieldBlenderExe.label = Localization.T("set_blender_exe");
            _btnBrowseBlender.text = Localization.T("btn_browse");
            _btnRescanBlender.text = Localization.T("btn_rescan_blender");
            _btnDrawerDownloadBlender.text = Localization.T("btn_download_blender");
            _popupPreviewRes.label = Localization.T("set_preview_res");
            _popupPreviewSamples.label = Localization.T("set_preview_samples");

            _fieldOutputFolder.label = Localization.T("set_output_folder");
            _btnChooseOutputFolder.text = Localization.T("btn_choose_folder");
            _popupCollider.label = Localization.T("set_default_collider");
            _popupRig.label = Localization.T("set_default_rig");
            _togAutoUv.label = Localization.T("set_auto_uv");
            _togBakeProc.label = Localization.T("set_bake_procedural");
            _popupBakeRes.label = Localization.T("set_bake_res");
            _togAutoAnim.label = Localization.T("set_auto_animator");
            _togAutoPrefab.label = Localization.T("set_auto_prefab");
            _togAutoSpawn.label = Localization.T("set_auto_spawn");
            _togReuseInstance.label = Localization.T("set_reuse_instance");
            _togKeepBlend.label = Localization.T("set_keep_blend");

            _fieldMaxPolyWarn.label = Localization.T("set_max_poly_warn");
            _togAutoDecimate.label = Localization.T("set_auto_decimate");
            _togProtectMats.label = Localization.T("set_protect_mats");
            _togAllowPython.label = Localization.T("set_allow_python");
            _togRestrictOutput.label = Localization.T("set_restrict_output");
            _togVerbose.label = Localization.T("set_verbose_logs");
            _togAutoCheckUpdate.label = Localization.T("set_auto_check_update");
            _btnDrawerCheckUpdate.text = Localization.T("check_update");
            _btnResetDefaults.text = Localization.T("btn_reset_defaults");

            RebuildToolsList();
        }

        private void RefreshLiveState(bool forceLogRebuild)
        {
            if (_root == null) return;

            bool mcpRunning = McpHttpServer.IsRunning;
            var rp = RenderPipelineDetector.Detect();
            string rpShort = rp == UnityRenderPipelineKind.URP ? "URP"
                : rp == UnityRenderPipelineKind.HDRP ? "HDRP"
                : rp == UnityRenderPipelineKind.BuiltIn ? "Built-in"
                : "SRP";

            // Topbar
            _statusDot.EnableInClassList("status-dot--on", mcpRunning);
            _statusDot.EnableInClassList("status-dot--off", !mcpRunning);
            _urlLabel.text = McpHttpServer.EndpointUrl;
            _serverSwitch.EnableInClassList("server-switch--on", mcpRunning);
            _serverSwitch.EnableInClassList("server-switch--off", !mcpRunning);
            _serverStatusText.text = Localization.T(mcpRunning ? "status_running" : "status_stopped");
            _serverStatusText.EnableInClassList("server-status-text--on", mcpRunning);
            _serverStatusText.EnableInClassList("server-status-text--off", !mcpRunning);
            _pipelineBadge.text = rpShort;

            // Workspace cards
            _kvProjectVal.text = UnityBlenderMcpSettings.ProjectName;
            _kvUnityVal.text = Application.unityVersion;
            _kvPipeVal.text = RenderPipelineDetector.GetDisplayName(rp);
            _kvPortVal.text = McpHttpServer.ActivePort > 0
                ? McpHttpServer.ActivePort.ToString()
                : UnityBlenderMcpSettings.Instance.mcpPort.ToString();

            string blenderExe = BlenderLocator.ResolveBlenderPath();
            _blenderBadge.text = _blenderRunningCached ? "ONLINE" : (string.IsNullOrEmpty(blenderExe) ? "MISSING" : "STANDBY");
            _blenderBadge.EnableInClassList("pill-badge--success", _blenderRunningCached);
            _blenderBadge.EnableInClassList("pill-badge--warning", !_blenderRunningCached && !string.IsNullOrEmpty(blenderExe));
            _blenderBadge.EnableInClassList("pill-badge--danger", !_blenderRunningCached && string.IsNullOrEmpty(blenderExe));

            _kvBlenderStateVal.text = _blenderRunningCached
                ? Localization.T("label_blender_ready")
                : (string.IsNullOrEmpty(blenderExe) ? Localization.T("label_blender_missing") : Localization.T("label_blender_standby"));
            _kvBlenderVerVal.text = string.IsNullOrEmpty(BlenderProcessManager.LastBlenderVersion) ? "—" : BlenderProcessManager.LastBlenderVersion;
            _kvBlenderExeVal.text = string.IsNullOrEmpty(blenderExe) ? "—" : blenderExe;
            if (!_isStartingBlender)
                _warmupBlenderBtn.text = Localization.T(_blenderRunningCached ? "btn_restart_blender" : "btn_warmup_blender");
            _stopBlenderBtn.EnableInClassList("is-hidden", !_blenderRunningCached);
            _workspaceDownloadBlenderBtn.EnableInClassList("is-hidden", !string.IsNullOrEmpty(blenderExe));

            // Footer live stats
            _footerCallsVal.text = $"{Localization.T("footer_calls")}: {McpHttpServer.TotalToolCalls}";
            _footerOkVal.text = $"✓ {McpHttpServer.SuccessfulToolCalls}";
            _footerBlenderVal.text = Localization.T(_blenderRunningCached ? "footer_blender_on" : "footer_blender_off");

            if (_activeTab == 3 || forceLogRebuild)
                RebuildLogsList(force: forceLogRebuild);
        }

        private void RefreshConfigPreview()
        {
            if (_codePreviewField == null) return;
            _previewModeHttpBtn.EnableInClassList("btn--primary", _configPreviewMode == 0);
            _previewModeStdioBtn.EnableInClassList("btn--primary", _configPreviewMode == 1);
            _previewModeGlobalBtn.EnableInClassList("btn--primary", _configPreviewMode == 2);

            if (_configPreviewMode == 0)
                _codePreviewField.SetValueWithoutNotify(BuildHttpMcpConfigJson());
            else if (_configPreviewMode == 1)
                _codePreviewField.SetValueWithoutNotify(BuildStdioMcpConfigJson(pinProject: true));
            else
                _codePreviewField.SetValueWithoutNotify(BuildStdioMcpConfigJson(pinProject: false));
        }

        private void RebuildToolsList()
        {
            if (_toolsListScroll == null) return;
            _toolsListScroll.Clear();

            string query = (_toolsSearchField?.value ?? "").Trim().ToLowerInvariant();
            var tools = new List<object>
            {
                new Dictionary<string, object>
                {
                    ["name"] = "unity_list_projects [stdio]",
                    ["description"] = "List all registered Unity Editor projects, ports, render pipelines, and online status (via Python~/mcp_server.py).",
                    ["inputSchema"] = new Dictionary<string, object> { ["properties"] = new Dictionary<string, object>() }
                },
                new Dictionary<string, object>
                {
                    ["name"] = "unity_select_project [stdio]",
                    ["description"] = "Dynamically switch the active target Unity project by project name, path substring, or port (via Python~/mcp_server.py).",
                    ["inputSchema"] = new Dictionary<string, object>
                    {
                        ["properties"] = new Dictionary<string, object>
                        {
                            ["project"] = null,
                            ["port"] = null
                        }
                    }
                }
            };
            tools.AddRange(McpToolRegistry.GetToolDefinitions());
            int shown = 0;

            foreach (var obj in tools)
            {
                if (!(obj is Dictionary<string, object> t)) continue;
                string name = MiniJson.GetString(t, "name", "");
                string desc = MiniJson.GetString(t, "description", "");
                if (!string.IsNullOrEmpty(query) &&
                    name.ToLowerInvariant().IndexOf(query, StringComparison.Ordinal) < 0 &&
                    desc.ToLowerInvariant().IndexOf(query, StringComparison.Ordinal) < 0)
                {
                    continue;
                }

                var card = new VisualElement();
                card.AddToClassList("tool-card");

                var nameLbl = new Label(name);
                nameLbl.AddToClassList("tool-card__name");
                card.Add(nameLbl);

                var descLbl = new Label(desc);
                descLbl.AddToClassList("tool-card__desc");
                card.Add(descLbl);

                var schema = MiniJson.GetDict(t, "inputSchema");
                var props = MiniJson.GetDict(schema, "properties");
                string paramsText = (props != null && props.Count > 0)
                    ? $"{Localization.T("tools_params")}: {string.Join(", ", props.Keys)}"
                    : Localization.T("tools_no_params");

                var paramLbl = new Label(paramsText);
                paramLbl.AddToClassList("tool-card__params");
                card.Add(paramLbl);

                _toolsListScroll.Add(card);
                shown++;
            }

            if (_toolsCountLabel != null)
                _toolsCountLabel.text = Localization.Tf("tools_count_fmt", shown);
        }

        private void RebuildLogsList(bool force)
        {
            if (_logsListScroll == null) return;
            var entries = McpHttpServer.GetStructuredLogsSnapshot();
            if (!force && entries.Count == _lastLogCount)
                return;
            _lastLogCount = entries.Count;

            _logsListScroll.Clear();
            string filter = (_logsSearchField?.value ?? "").Trim().ToLowerInvariant();

            int shown = 0;
            for (int i = entries.Count - 1; i >= 0; i--)
            {
                var e = entries[i];
                if (!string.IsNullOrEmpty(filter) &&
                    e.Message.ToLowerInvariant().IndexOf(filter, StringComparison.Ordinal) < 0 &&
                    e.Level.ToLowerInvariant().IndexOf(filter, StringComparison.Ordinal) < 0)
                {
                    continue;
                }

                var row = new VisualElement();
                row.AddToClassList("log-row");

                var timeLbl = new Label(e.Timestamp);
                timeLbl.AddToClassList("log-row__time");
                row.Add(timeLbl);

                var lvlLbl = new Label(e.Level);
                lvlLbl.AddToClassList("log-row__level");
                if (e.Level == "OK") lvlLbl.AddToClassList("log-row__level--ok");
                else if (e.Level == "ERR") lvlLbl.AddToClassList("log-row__level--err");
                else lvlLbl.AddToClassList("log-row__level--info");
                row.Add(lvlLbl);

                var msgLbl = new Label(e.Message);
                msgLbl.AddToClassList("log-row__msg");
                row.Add(msgLbl);

                _logsListScroll.Add(row);
                shown++;
            }

            _logsEmptyLabel?.EnableInClassList("is-hidden", shown > 0);
        }

        private static VisualElement CreateKvRow(out Label keyLabel, out Label valLabel, bool boldVal = false)
        {
            var row = new VisualElement();
            row.AddToClassList("kv-row");
            keyLabel = new Label();
            keyLabel.AddToClassList("kv-key");
            valLabel = new Label();
            valLabel.AddToClassList("kv-val");
            if (boldVal) valLabel.AddToClassList("kv-val--bold");
            row.Add(keyLabel);
            row.Add(valLabel);
            return row;
        }

        private static string BuildHttpMcpConfigJson()
        {
            string serverKey = $"unity-blender-{UnityAssetPipeline.SanitizeAssetName(UnityBlenderMcpSettings.ProjectName).ToLowerInvariant()}";
            var root = new Dictionary<string, object>
            {
                ["mcpServers"] = new Dictionary<string, object>
                {
                    [serverKey] = new Dictionary<string, object>
                    {
                        ["url"] = McpHttpServer.EndpointUrl
                    }
                }
            };
            return MiniJson.Serialize(root, pretty: true);
        }

        private static string BuildStdioMcpConfigJson(bool pinProject)
        {
            string scriptPath = Path.Combine(UnityBlenderMcpSettings.GetPythonScriptsDir(), "mcp_server.py");
            var args = new List<object> { scriptPath };
            if (pinProject)
            {
                args.Add("--project");
                args.Add(UnityBlenderMcpSettings.ProjectName);
            }
            var root = new Dictionary<string, object>
            {
                ["mcpServers"] = new Dictionary<string, object>
                {
                    ["unity-blender-mcp"] = new Dictionary<string, object>
                    {
                        ["command"] = "python",
                        ["args"] = args
                    }
                }
            };
            return MiniJson.Serialize(root, pretty: true);
        }
    }
}
