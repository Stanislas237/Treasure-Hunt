using System;
using System.Collections.Generic;
using TreasureNet;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

/// <summary>
/// Panneau de mesures et de réglages réseau (PC et Android).
///
/// - Un bouton "NET" toujours visible ouvre / ferme le panneau (touche F3 aussi sur PC).
/// - Onglet "Stats" : latence, gigue, perte, débit, sécurité, deux graphiques.
/// - Onglet "Réglages" : simulateur de mauvais réseau et paramètres du jeu.
///
/// L'interface est construite par le code : rien à placer dans la scène, rien à relier.
/// Les mesures viennent de NetStats (une par seconde, même panneau fermé).
/// </summary>
public class NetHud : MonoBehaviour
{
    // ---- Apparence ----
    private static readonly Color PanelBg = new(0.07f, 0.08f, 0.11f, 0.94f);
    private static readonly Color Accent = new(0.20f, 0.55f, 0.95f, 1f);
    private static readonly Color ButtonBg = new(0.22f, 0.25f, 0.32f, 1f);
    private static readonly Color TextMain = new(0.93f, 0.95f, 0.98f, 1f);
    private static readonly Color TextDim = new(0.62f, 0.68f, 0.78f, 1f);
    private static readonly Color Good = new(0.35f, 0.85f, 0.50f, 1f);
    private static readonly Color Warn = new(0.98f, 0.75f, 0.25f, 1f);
    private static readonly Color Bad = new(0.95f, 0.35f, 0.35f, 1f);

    private const int GraphSamples = 120; // 2 minutes à 1 mesure par seconde

    private Font font;
    private NetStats stats;

    private RectTransform safeRoot;      // zone sûre de l'écran (hors encoches et barres système)
    private Transform contentRoot;       // contenu défilant des onglets
    private ScrollRect scrollRect;
    private Rect lastSafeArea;
    private int lastScreenWidth, lastScreenHeight;

    private GameObject panel, statsTab, settingsTab;
    private Image tabStatsImage, tabSettingsImage;

    private Text txtRole, txtLatency, txtJitter, txtLoss, txtRate, txtSecurity, txtServer, txtCongestion, txtExport;
    private Text txtPingGraph, txtRateGraph;
    private Text lblSimLoss, lblSimDelay, lblSimBandwidth, lblClientRate, lblServerRate, lblInterp, lblNotHost;
    private GameObject serverRateRow, simBandwidthRow;
    private MiniGraph pingGraph, rateGraph;

    private readonly List<float> pingSeries = new();
    private readonly List<float> rateSeries = new();
    private float nextRefresh;

    // Débit UDP total du serveur (hôte uniquement), mesuré sur une seconde
    private float serverUpBps, serverDownBps, serverRateTime;
    private long serverLastSent, serverLastReceived;

    // ------------------------------------------------------------------ Cycle de vie

    private void Awake()
    {
        TryGetComponent(out stats);
        if (stats == null) stats = gameObject.AddComponent<NetStats>();

        // Police intégrée à Unity (gère les accents, aucune dépendance à TextMeshPro)
        font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        if (font == null) font = Font.CreateDynamicFontFromOSFont("Arial", 16);

        EnsureEventSystem();
        BuildUi();
        SetPanelVisible(false); // panneau fermé au départ : seul le bouton NET est visible
    }

    private void Update()
    {
        if (Screen.safeArea != lastSafeArea || Screen.width != lastScreenWidth || Screen.height != lastScreenHeight)
            ApplySafeArea();

        Keyboard kb = Keyboard.current;
        if (kb != null && kb.f3Key.wasPressedThisFrame)
            Toggle();

        UpdateServerRate();

        if (panel.activeSelf && Time.unscaledTime >= nextRefresh)
        {
            nextRefresh = Time.unscaledTime + 0.25f; // 4 rafraîchissements par seconde suffisent
            Refresh();
        }
    }

    private void OnDestroy()
    {
        pingGraph?.Dispose();
        rateGraph?.Dispose();
    }

    private void UpdateServerRate()
    {
        GameServer server = NetCore.Instance.Server;
        if (server == null) return;
        float dt = Time.unscaledTime - serverRateTime;
        if (dt < 1f) return;
        serverUpBps = (server.UdpBytesSent - serverLastSent) / dt;
        serverDownBps = (server.UdpBytesReceived - serverLastReceived) / dt;
        serverLastSent = server.UdpBytesSent;
        serverLastReceived = server.UdpBytesReceived;
        serverRateTime = Time.unscaledTime;
    }

    private void Toggle() => SetPanelVisible(!panel.activeSelf);

    private void SetPanelVisible(bool visible)
    {
        panel.SetActive(visible);
        if (visible) Refresh();
    }

    private void SetTab(bool statsVisible)
    {
        statsTab.SetActive(statsVisible);
        settingsTab.SetActive(!statsVisible);
        tabStatsImage.color = statsVisible ? Accent : ButtonBg;
        tabSettingsImage.color = statsVisible ? ButtonBg : Accent;
        if (scrollRect != null) scrollRect.verticalNormalizedPosition = 1f; // retour en haut
        Refresh();
    }

    /// <summary>
    /// Cale l'interface dans la "zone sûre" : sur un téléphone, on évite les encoches, les coins arrondis
    /// et les barres système ; sur PC, c'est tout l'écran. Recalculée si l'écran change (rotation, fenêtre).
    /// </summary>
    private void ApplySafeArea()
    {
        lastSafeArea = Screen.safeArea;
        lastScreenWidth = Screen.width;
        lastScreenHeight = Screen.height;
        if (safeRoot == null || Screen.width <= 0 || Screen.height <= 0) return;

        Vector2 min = lastSafeArea.position;
        Vector2 max = lastSafeArea.position + lastSafeArea.size;
        min.x /= Screen.width; min.y /= Screen.height;
        max.x /= Screen.width; max.y /= Screen.height;

        safeRoot.anchorMin = min;
        safeRoot.anchorMax = max;
        safeRoot.offsetMin = safeRoot.offsetMax = Vector2.zero;
    }

    // ------------------------------------------------------------------ Construction de l'interface

    private static void EnsureEventSystem()
    {
        // Sans EventSystem, les boutons ne reçoivent ni clic ni toucher
        if (FindFirstObjectByType<EventSystem>() != null) return;
        new GameObject("EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));
    }

    private void BuildUi()
    {
        // Canevas au-dessus de tout, qui s'adapte à la taille de l'écran (téléphone comme PC)
        var canvasGo = new GameObject("NetHudCanvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        canvasGo.transform.SetParent(transform, false);
        var canvas = canvasGo.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 500;
        var scaler = canvasGo.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1280, 720);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
        scaler.matchWidthOrHeight = 0.5f;
        // Tout le reste vit dans la zone sûre
        var safeGo = new GameObject("SafeArea", typeof(RectTransform));
        safeGo.transform.SetParent(canvasGo.transform, false);
        safeRoot = (RectTransform)safeGo.transform;
        ApplySafeArea();
        Transform root = safeRoot;

        // Bouton NET : au milieu du bord gauche, toujours visible
        Button toggle = MakeButton(root, "NET", new Vector2(92, 56), Accent, Toggle);
        AnchorLeftMiddle((RectTransform)toggle.transform, new Vector2(8, 0));

        // Panneau : toute la hauteur de la zone sûre (moins une marge), largeur fixe.
        // Il ne peut donc JAMAIS dépasser de l'écran ; si le contenu est trop long, il défile.
        panel = new GameObject("Panel", typeof(RectTransform), typeof(Image), typeof(VerticalLayoutGroup));
        panel.transform.SetParent(root, false);
        var prt = (RectTransform)panel.transform;
        prt.anchorMin = new Vector2(0f, 0f);
        prt.anchorMax = new Vector2(0f, 1f);
        prt.pivot = new Vector2(0f, 0.5f);
        prt.anchoredPosition = new Vector2(110, 0);
        prt.sizeDelta = new Vector2(500, -24); // largeur 500, hauteur = zone sûre - 24
        panel.GetComponent<Image>().color = PanelBg;
        var vlg = panel.GetComponent<VerticalLayoutGroup>();
        vlg.padding = new RectOffset(16, 16, 12, 14);
        vlg.spacing = 8;
        vlg.childControlWidth = vlg.childControlHeight = true;
        vlg.childForceExpandWidth = true;
        vlg.childForceExpandHeight = false;

        // En-tête : titre + fermer (toujours visible)
        GameObject header = MakeRow(panel.transform, 8);
        Text title = MakeText(header.transform, "Réseau", 26, TextMain, FontStyle.Bold);
        title.GetComponent<LayoutElement>().flexibleWidth = 1;
        MakeButton(header.transform, "X", new Vector2(56, 48), ButtonBg, () => SetPanelVisible(false));

        // Onglets (toujours visibles, hors de la zone défilante)
        GameObject tabs = MakeRow(panel.transform, 8);
        Button bStats = MakeButton(tabs.transform, "Stats", new Vector2(0, 50), Accent, () => SetTab(true));
        Button bSettings = MakeButton(tabs.transform, "Réglages", new Vector2(0, 50), ButtonBg, () => SetTab(false));
        bStats.GetComponent<LayoutElement>().flexibleWidth = 1;
        bSettings.GetComponent<LayoutElement>().flexibleWidth = 1;
        tabStatsImage = bStats.GetComponent<Image>();
        tabSettingsImage = bSettings.GetComponent<Image>();

        // Zone défilante : occupe tout l'espace restant (souris : molette ; tactile : glisser)
        var scrollGo = new GameObject("Scroll", typeof(RectTransform), typeof(Image), typeof(ScrollRect), typeof(RectMask2D), typeof(LayoutElement));
        scrollGo.transform.SetParent(panel.transform, false);
        scrollGo.GetComponent<Image>().color = Color.clear; // invisible, mais reçoit les glissements
        var scrollElement = scrollGo.GetComponent<LayoutElement>();
        scrollElement.flexibleHeight = 1f;
        scrollElement.minHeight = 120f;

        var contentGo = new GameObject("Content", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
        contentGo.transform.SetParent(scrollGo.transform, false);
        var crt = (RectTransform)contentGo.transform;
        crt.anchorMin = new Vector2(0f, 1f);
        crt.anchorMax = new Vector2(1f, 1f);
        crt.pivot = new Vector2(0.5f, 1f);
        crt.anchoredPosition = Vector2.zero;
        crt.sizeDelta = Vector2.zero;
        var cvlg = contentGo.GetComponent<VerticalLayoutGroup>();
        cvlg.spacing = 8;
        cvlg.padding = new RectOffset(0, 0, 0, 8);
        cvlg.childControlWidth = cvlg.childControlHeight = true;
        cvlg.childForceExpandWidth = true;
        cvlg.childForceExpandHeight = false;
        contentGo.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        scrollRect = scrollGo.GetComponent<ScrollRect>();
        scrollRect.content = crt;
        scrollRect.horizontal = false;
        scrollRect.vertical = true;
        scrollRect.movementType = ScrollRect.MovementType.Clamped;
        scrollRect.scrollSensitivity = 40f;
        contentRoot = contentGo.transform;

        BuildStatsTab();
        BuildSettingsTab();
        SetTab(true);
    }

    private void BuildStatsTab()
    {
        statsTab = MakeColumn(contentRoot, "StatsTab");
        Transform t = statsTab.transform;

        txtRole = MakeText(t, "", 19, TextDim);
        MakeSection(t, "LATENCE");
        txtLatency = MakeText(t, "", 22, TextMain, FontStyle.Bold);
        txtJitter = MakeText(t, "", 19, TextDim);

        MakeSection(t, "FIABILITÉ ET DÉBIT");
        txtLoss = MakeText(t, "", 20, TextMain);
        txtRate = MakeText(t, "", 20, TextMain);

        txtPingGraph = MakeText(t, "", 17, TextDim);
        pingGraph = MakeGraph(t);
        txtRateGraph = MakeText(t, "", 17, TextDim);
        rateGraph = MakeGraph(t);

        MakeSection(t, "SÉCURITÉ");
        txtSecurity = MakeText(t, "", 19, TextMain);
        txtServer = MakeText(t, "", 19, TextDim);

        MakeSection(t, "CONGESTION (CADENCE DE SNAPSHOTS PAR JOUEUR)");
        txtCongestion = MakeText(t, "", 19, TextMain);

        MakeSection(t, "EXPORT");
        MakeButton(t, "Exporter les mesures (CSV)", new Vector2(0, 50), Accent, () =>
        {
            try { txtExport.text = "Fichier : " + stats.ExportCsv(); }
            catch (Exception e) { txtExport.text = "Échec de l'export : " + e.Message; }
        });
        txtExport = MakeText(t, "", 16, TextDim);
    }

    private void BuildSettingsTab()
    {
        settingsTab = MakeColumn(contentRoot, "SettingsTab");
        Transform t = settingsTab.transform;
        NetCore core = NetCore.Instance;

        MakeSection(t, "SIMULATEUR DE MAUVAIS RÉSEAU (UDP SORTANT DE CE PC)");
        lblSimLoss = MakeAdjustRow(t, out _,
            () => core.SetSimulation(core.SimLossPercent - 5, core.SimDelayMs),
            () => core.SetSimulation(core.SimLossPercent + 5, core.SimDelayMs));
        lblSimDelay = MakeAdjustRow(t, out _,
            () => core.SetSimulation(core.SimLossPercent, core.SimDelayMs - 50),
            () => core.SetSimulation(core.SimLossPercent, core.SimDelayMs + 50));
        lblSimBandwidth = MakeAdjustRow(t, out simBandwidthRow,
            () => core.SetBandwidthLimit(core.SimBandwidthBps <= 1000 ? 0 : core.SimBandwidthBps - 1000),
            () => core.SetBandwidthLimit(core.SimBandwidthBps + 1000));
        MakeButton(t, "Tout remettre à zéro", new Vector2(0, 48), ButtonBg, () => { core.SetSimulation(0, 0); core.SetBandwidthLimit(0); });

        MakeSection(t, "PARAMÈTRES DU JEU");
        lblClientRate = MakeAdjustRow(t, out _,
            () => NetConfig.ClientSendRateHz = Mathf.Max(5, NetConfig.ClientSendRateHz - 5),
            () => NetConfig.ClientSendRateHz = Mathf.Min(60, NetConfig.ClientSendRateHz + 5));
        lblServerRate = MakeAdjustRow(t, out serverRateRow,
            () => NetConfig.ServerSnapshotRateHz = Mathf.Max(5, NetConfig.ServerSnapshotRateHz - 5),
            () => NetConfig.ServerSnapshotRateHz = Mathf.Min(60, NetConfig.ServerSnapshotRateHz + 5));
        lblInterp = MakeAdjustRow(t, out _,
            () => NetConfig.InterpolationDelaySec = Mathf.Max(0f, NetConfig.InterpolationDelaySec - 0.05f),
            () => NetConfig.InterpolationDelaySec = Mathf.Min(0.5f, NetConfig.InterpolationDelaySec + 0.05f));
        lblNotHost = MakeText(t, "La fréquence des snapshots est réglée par l'hôte.", 17, TextDim);
    }

    // ------------------------------------------------------------------ Mise à jour de l'affichage

    private void Refresh()
    {
        NetCore core = NetCore.Instance;
        GameClient c = core.Client;
        if (c == null || stats == null) return;

        if (statsTab.activeSelf) RefreshStats(core, c);
        else RefreshSettings(core);
    }

    private void RefreshStats(NetCore core, GameClient c)
    {
        NetSample s = stats.Latest;
        ComputeLatency(out float mean, out float max, out float jitter);

        txtRole.text = (core.IsHost ? "Hôte" : "Client") + "  |  joueur n°" + c.PlayerId + "  |  " + c.Status
                       + "  |  " + c.Lobby.Count + " joueur(s)";

        txtLatency.text = "Ping TCP " + Ms(c.TcpPingMs) + "     Ping UDP " + Ms(c.UdpPingMs);
        txtLatency.color = QualityColor(c.UdpPingMs);
        txtJitter.text = "UDP sur 30 s : moy. " + mean.ToString("F1") + " ms, max " + max.ToString("F1")
                         + " ms, gigue " + jitter.ToString("F1") + " ms";

        long total = c.SnapshotsReceived + c.SnapshotsLost;
        float lossTotal = total > 0 ? 100f * c.SnapshotsLost / total : 0f;
        txtLoss.text = "Snapshots reçus " + c.SnapshotsReceived + "   perdus " + c.SnapshotsLost
                       + " (" + lossTotal.ToString("F1") + " %)";
        txtLoss.color = lossTotal < 1f ? TextMain : (lossTotal < 5f ? Warn : Bad);

        txtRate.text = "UDP  envoi " + Rate(s.UdpUpBps) + "   réception " + Rate(s.UdpDownBps)
                       + "\nTCP  envoi " + Rate(s.TcpUpBps) + "   réception " + Rate(s.TcpDownBps)
                       + "\nSnapshots reçus : " + s.SnapshotsPerSec.ToString("F1") + " /s (pertes sur la dernière seconde : " + s.LossPercent.ToString("F0") + " %)";

        // Graphiques
        FillSeries(pingSeries, h => h.UdpPingMs);
        float pingMax = NiceMax(MaxOf(pingSeries), 20f, 50f, 100f, 200f, 500f, 1000f);
        txtPingGraph.text = "Ping UDP (ms) sur 2 min, échelle 0 à " + pingMax.ToString("F0") + " ms";
        pingGraph.Draw(pingSeries, pingMax, v => v < 60f ? Good : (v < 150f ? Warn : Bad));

        FillSeries(rateSeries, h => h.UdpDownBps);
        float rateMax = NiceMax(MaxOf(rateSeries), 500f, 1000f, 2000f, 5000f, 10000f, 20000f, 50000f, 100000f);
        txtRateGraph.text = "Réception UDP sur 2 min, échelle 0 à " + Rate(rateMax);
        rateGraph.Draw(rateSeries, rateMax, v => Accent);

        // Sécurité
        string fp = NetSecurity.Fingerprint;
        txtSecurity.text = "TCP : " + (NetSecurity.UseTls ? "chiffré (TLS 1.2, certificat épinglé " + (fp.Length > 12 ? fp[..12] : fp) + "…)" : "NON CHIFFRÉ (-notls)")
                           + "\nUDP : authentifié (HMAC-SHA256, compteur anti-rejeu)"
                           + "\nDatagrammes rejetés (reçus par ce client) : " + c.UdpRejected;
        txtSecurity.color = NetSecurity.UseTls ? TextMain : Warn;

        if (core.IsHost && core.Server != null)
        {
            txtServer.gameObject.SetActive(true);
            txtServer.text = "Serveur : positions refusées " + core.Server.RejectedUpdates
                             + " | datagrammes rejetés " + core.Server.RejectedDatagrams
                             + " | expulsions (flood) " + core.Server.FloodKicks;
        }
        else txtServer.gameObject.SetActive(false);

        // Congestion : l'hôte voit la cadence de tous les joueurs, un client voit la sienne
        txtCongestion.text = core.IsHost && core.Server != null
            ? "Débit UDP du serveur : envoi " + Rate(serverUpBps) + "  réception " + Rate(serverDownBps)
              + "\nCadence par joueur : " + core.Server.CongestionSummary()
            : "Cadence reçue : " + s.SnapshotsPerSec.ToString("F1") + " snapshots/s (le serveur la réduit si le réseau est saturé)";
    }

    private void RefreshSettings(NetCore core)
    {
        lblSimLoss.text = "Perte simulée : " + core.SimLossPercent + " %";
        lblSimDelay.text = "Retard simulé : " + core.SimDelayMs + " ms";
        lblSimBandwidth.text = "Débit max du serveur : " + (core.SimBandwidthBps <= 0 ? "illimité" : (core.SimBandwidthBps / 1000f).ToString("F0") + " ko/s");
        simBandwidthRow.SetActive(core.IsHost);
        lblClientRate.text = "Envoi du client : " + NetConfig.ClientSendRateHz + " /s";
        lblServerRate.text = "Snapshots du serveur : " + NetConfig.ServerSnapshotRateHz + " /s";
        lblInterp.text = "Retard d'interpolation : " + Mathf.RoundToInt(NetConfig.InterpolationDelaySec * 1000) + " ms";
        serverRateRow.SetActive(core.IsHost);
        lblNotHost.gameObject.SetActive(!core.IsHost);
    }

    /// <summary>Moyenne, maximum et gigue (écart moyen entre deux pings successifs) des 30 dernières secondes.</summary>
    private void ComputeLatency(out float mean, out float max, out float jitter)
    {
        mean = max = jitter = 0f;
        int n = 0, diffs = 0;
        float previous = -1f, sumDiff = 0f;
        for (int i = Mathf.Max(0, stats.History.Count - 30); i < stats.History.Count; i++)
        {
            float p = stats.History[i].UdpPingMs;
            if (p < 0f) continue;
            mean += p;
            if (p > max) max = p;
            n++;
            if (previous >= 0f) { sumDiff += Mathf.Abs(p - previous); diffs++; }
            previous = p;
        }
        if (n > 0) mean /= n;
        if (diffs > 0) jitter = sumDiff / diffs;
    }

    private void FillSeries(List<float> target, Func<NetSample, float> selector)
    {
        target.Clear();
        int start = Mathf.Max(0, stats.History.Count - GraphSamples);
        for (int i = start; i < stats.History.Count; i++)
            target.Add(selector(stats.History[i]));
    }

    private static float MaxOf(List<float> values)
    {
        float max = 0f;
        foreach (float v in values) if (v > max) max = v;
        return max;
    }

    /// <summary>Plus petite échelle "ronde" qui contient la valeur (pour que le graphique reste lisible).</summary>
    private static float NiceMax(float value, params float[] steps)
    {
        foreach (float s in steps) if (value <= s) return s;
        return steps[^1];
    }

    private static string Ms(double ms) => ms < 0 ? "-" : ms.ToString("F1") + " ms";

    private static string Rate(float bytesPerSecond) =>
        bytesPerSecond >= 1000f ? (bytesPerSecond / 1000f).ToString("F1") + " ko/s" : bytesPerSecond.ToString("F0") + " o/s";

    private static Color QualityColor(double ms) => ms < 0 ? TextMain : (ms < 60 ? Good : (ms < 150 ? Warn : Bad));

    // ------------------------------------------------------------------ Fabrique d'éléments d'interface

    private static void AnchorLeftMiddle(RectTransform rt, Vector2 position)
    {
        rt.anchorMin = rt.anchorMax = new Vector2(0f, 0.5f);
        rt.pivot = new Vector2(0f, 0.5f);
        rt.anchoredPosition = position;
    }

    private GameObject MakeColumn(Transform parent, string name)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(VerticalLayoutGroup));
        go.transform.SetParent(parent, false);
        var v = go.GetComponent<VerticalLayoutGroup>();
        v.spacing = 6;
        v.childControlWidth = v.childControlHeight = true;
        v.childForceExpandWidth = true;
        v.childForceExpandHeight = false;
        return go;
    }

    private GameObject MakeRow(Transform parent, float spacing)
    {
        var go = new GameObject("Row", typeof(RectTransform), typeof(HorizontalLayoutGroup));
        go.transform.SetParent(parent, false);
        var h = go.GetComponent<HorizontalLayoutGroup>();
        h.spacing = spacing;
        h.childAlignment = TextAnchor.MiddleLeft;
        h.childControlWidth = h.childControlHeight = true;
        h.childForceExpandWidth = false;
        h.childForceExpandHeight = false;
        return go;
    }

    private Text MakeText(Transform parent, string content, int size, Color color,
                          FontStyle style = FontStyle.Normal, TextAnchor anchor = TextAnchor.MiddleLeft)
    {
        var go = new GameObject("Text", typeof(RectTransform), typeof(Text), typeof(LayoutElement));
        go.transform.SetParent(parent, false);
        var t = go.GetComponent<Text>();
        t.font = font;
        t.fontSize = size;
        t.fontStyle = style;
        t.color = color;
        t.alignment = anchor;
        t.text = content;
        t.horizontalOverflow = HorizontalWrapMode.Wrap;
        t.verticalOverflow = VerticalWrapMode.Overflow;
        t.raycastTarget = false;
        go.GetComponent<LayoutElement>().minHeight = size * 1.4f;
        return t;
    }

    private void MakeSection(Transform parent, string title)
    {
        Text t = MakeText(parent, title, 16, Accent, FontStyle.Bold);
        t.GetComponent<LayoutElement>().minHeight = 30f;
    }

    private Button MakeButton(Transform parent, string label, Vector2 size, Color bg, UnityAction onClick)
    {
        var go = new GameObject("Button " + label, typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
        go.transform.SetParent(parent, false);

        var image = go.GetComponent<Image>();
        image.color = bg;

        var element = go.GetComponent<LayoutElement>();
        element.minHeight = element.preferredHeight = size.y;
        if (size.x > 0) element.minWidth = element.preferredWidth = size.x;
        ((RectTransform)go.transform).sizeDelta = size;

        var button = go.GetComponent<Button>();
        button.targetGraphic = image;
        button.onClick.AddListener(onClick);

        Text text = MakeText(go.transform, label, 22, Color.white, FontStyle.Bold, TextAnchor.MiddleCenter);
        var trt = (RectTransform)text.transform;
        trt.anchorMin = Vector2.zero;
        trt.anchorMax = Vector2.one;
        trt.offsetMin = trt.offsetMax = Vector2.zero;
        Destroy(text.GetComponent<LayoutElement>());
        return button;
    }

    /// <summary>Une ligne "texte  [-]  [+]" ; retourne le texte à mettre à jour.</summary>
    private Text MakeAdjustRow(Transform parent, out GameObject row, UnityAction minus, UnityAction plus)
    {
        row = MakeRow(parent, 8);
        Text label = MakeText(row.transform, "", 20, TextMain);
        label.GetComponent<LayoutElement>().flexibleWidth = 1;
        MakeButton(row.transform, "-", new Vector2(70, 50), ButtonBg, minus);
        MakeButton(row.transform, "+", new Vector2(70, 50), ButtonBg, plus);
        return label;
    }

    private MiniGraph MakeGraph(Transform parent)
    {
        var go = new GameObject("Graph", typeof(RectTransform), typeof(RawImage), typeof(LayoutElement));
        go.transform.SetParent(parent, false);
        go.GetComponent<LayoutElement>().minHeight = go.GetComponent<LayoutElement>().preferredHeight = 64f;
        return new MiniGraph(go.GetComponent<RawImage>());
    }

    // ------------------------------------------------------------------ Mini graphique à barres

    /// <summary>
    /// Graphique dessiné pixel par pixel dans une petite texture : une colonne par mesure,
    /// la plus récente à droite. Simple, léger, sans dépendance.
    /// </summary>
    private class MiniGraph
    {
        private const int Width = GraphSamples, Height = 42;
        private static readonly Color32 Background = new(18, 22, 30, 255);

        private readonly Texture2D texture;
        private readonly Color32[] pixels = new Color32[Width * Height];

        public MiniGraph(RawImage target)
        {
            texture = new Texture2D(Width, Height, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            target.texture = texture;
        }

        public void Draw(List<float> values, float max, Func<float, Color> colorOf)
        {
            for (int i = 0; i < pixels.Length; i++) pixels[i] = Background;

            int count = Mathf.Min(values.Count, Width);
            for (int i = 0; i < count; i++)
            {
                float v = values[values.Count - count + i];
                if (v < 0f) continue; // pas de mesure à cet instant
                int h = Mathf.Clamp(Mathf.RoundToInt(v / max * (Height - 1)), v > 0f ? 1 : 0, Height - 1);
                Color32 color = colorOf(v);
                int x = Width - count + i; // alignées à droite
                for (int y = 0; y < h; y++) pixels[y * Width + x] = color;
            }
            texture.SetPixels32(pixels);
            texture.Apply(false);
        }

        public void Dispose()
        {
            if (texture != null) Destroy(texture);
        }

        private static void Destroy(UnityEngine.Object o) => UnityEngine.Object.Destroy(o);
    }
}
