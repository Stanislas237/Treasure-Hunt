using TreasureNet;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Panneau de mesures et de réglages réseau, affiché en jeu (F3 pour le masquer sur PC).
///
/// Il sert pour la démo et pour le rapport : on modifie un paramètre (perte, retard, fréquence...)
/// et on observe immédiatement l'effet sur le ping, les paquets perdus, le débit et la fluidité.
/// </summary>
public class NetHud : MonoBehaviour
{
    private bool visible = true;

    private float lastTime;
    private long lastUdpSent, lastUdpRecv, lastTcpSent, lastTcpRecv;
    private float udpUp, udpDown, tcpUp, tcpDown; // octets par seconde

    private void Update()
    {
        Keyboard kb = Keyboard.current;
        if (kb != null && kb.f3Key.wasPressedThisFrame)
            visible = !visible;

        GameClient c = NetCore.Instance.Client;
        if (c == null) return;

        // Débit mesuré sur des fenêtres d'une seconde
        float now = Time.unscaledTime;
        float dt = now - lastTime;
        if (dt >= 1f)
        {
            udpUp = (c.UdpBytesSent - lastUdpSent) / dt;
            udpDown = (c.UdpBytesReceived - lastUdpRecv) / dt;
            tcpUp = (c.TcpBytesSent - lastTcpSent) / dt;
            tcpDown = (c.TcpBytesReceived - lastTcpRecv) / dt;
            lastUdpSent = c.UdpBytesSent; lastUdpRecv = c.UdpBytesReceived;
            lastTcpSent = c.TcpBytesSent; lastTcpRecv = c.TcpBytesReceived;
            lastTime = now;
        }
    }

    private void OnGUI()
    {
        if (!visible) return;
        NetCore core = NetCore.Instance;
        GameClient c = core.Client;
        if (c == null) return;

        GUI.matrix = Matrix4x4.Scale(Vector3.one * 1.2f);
        GUILayout.BeginArea(new Rect(8, 8, 330, 560), GUI.skin.box);

        GUILayout.Label("RÉSEAU (F3 : masquer)");
        GUILayout.Label("Ping TCP : " + Fmt(c.TcpPingMs) + "    Ping UDP : " + Fmt(c.UdpPingMs));

        long total = c.SnapshotsReceived + c.SnapshotsLost;
        float lossPct = total > 0 ? 100f * c.SnapshotsLost / total : 0f;
        GUILayout.Label("Snapshots reçus : " + c.SnapshotsReceived + "   perdus : " + c.SnapshotsLost
                        + " (" + lossPct.ToString("F1") + " %)");

        GUILayout.Label("UDP  ↑ " + udpUp.ToString("F0") + " o/s   ↓ " + udpDown.ToString("F0") + " o/s");
        GUILayout.Label("TCP  ↑ " + tcpUp.ToString("F0") + " o/s   ↓ " + tcpDown.ToString("F0") + " o/s");

        if (core.IsHost)
            GUILayout.Label("Positions refusées (serveur) : " + core.Server.RejectedUpdates);

        GUILayout.Space(6);
        GUILayout.Label("--- Simulateur de mauvais réseau (UDP sortant) ---");
        GUILayout.BeginHorizontal();
        GUILayout.Label("Perte : " + core.SimLossPercent + " %");
        if (GUILayout.Button("-5")) core.SetSimulation(core.SimLossPercent - 5, core.SimDelayMs);
        if (GUILayout.Button("+5")) core.SetSimulation(core.SimLossPercent + 5, core.SimDelayMs);
        GUILayout.EndHorizontal();
        GUILayout.BeginHorizontal();
        GUILayout.Label("Retard : " + core.SimDelayMs + " ms");
        if (GUILayout.Button("-50")) core.SetSimulation(core.SimLossPercent, core.SimDelayMs - 50);
        if (GUILayout.Button("+50")) core.SetSimulation(core.SimLossPercent, core.SimDelayMs + 50);
        GUILayout.EndHorizontal();

        GUILayout.Space(6);
        GUILayout.Label("--- Paramètres du jeu ---");
        GUILayout.BeginHorizontal();
        GUILayout.Label("Envoi client : " + NetConfig.ClientSendRateHz + " /s");
        if (GUILayout.Button("-5")) NetConfig.ClientSendRateHz = Mathf.Max(5, NetConfig.ClientSendRateHz - 5);
        if (GUILayout.Button("+5")) NetConfig.ClientSendRateHz = Mathf.Min(60, NetConfig.ClientSendRateHz + 5);
        GUILayout.EndHorizontal();

        if (core.IsHost)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("Snapshots serveur : " + NetConfig.ServerSnapshotRateHz + " /s");
            if (GUILayout.Button("-5")) NetConfig.ServerSnapshotRateHz = Mathf.Max(5, NetConfig.ServerSnapshotRateHz - 5);
            if (GUILayout.Button("+5")) NetConfig.ServerSnapshotRateHz = Mathf.Min(60, NetConfig.ServerSnapshotRateHz + 5);
            GUILayout.EndHorizontal();
        }

        GUILayout.BeginHorizontal();
        GUILayout.Label("Retard d'interpolation : " + Mathf.RoundToInt(NetConfig.InterpolationDelaySec * 1000) + " ms");
        if (GUILayout.Button("-50")) NetConfig.InterpolationDelaySec = Mathf.Max(0f, NetConfig.InterpolationDelaySec - 0.05f);
        if (GUILayout.Button("+50")) NetConfig.InterpolationDelaySec = Mathf.Min(0.5f, NetConfig.InterpolationDelaySec + 0.05f);
        GUILayout.EndHorizontal();

        GUILayout.EndArea();
    }

    private static string Fmt(double ms) => ms < 0 ? "-" : ms.ToString("F1") + " ms";
}
