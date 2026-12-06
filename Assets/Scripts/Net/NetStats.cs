using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using TreasureNet;
using UnityEngine;

/// <summary>Une mesure du réseau, prise chaque seconde.</summary>
public struct NetSample
{
    public float Time;                       // secondes depuis le lancement de l'application
    public float TcpPingMs, UdpPingMs;       // -1 si pas encore mesuré
    public float UdpUpBps, UdpDownBps;       // octets par seconde (applicatifs)
    public float TcpUpBps, TcpDownBps;
    public float LossPercent;                // snapshots perdus pendant la dernière seconde
    public float SnapshotsPerSec;            // cadence de snapshots réellement reçue (baisse en cas de congestion)
    public long SnapshotsReceived, SnapshotsLost; // cumul depuis le début de la partie
}

/// <summary>
/// Prend une mesure par seconde, même quand le panneau est fermé, et garde les 10 dernières minutes.
/// Le HUD l'affiche ; l'export CSV du jalon suivant s'abonnera à SampleTaken.
/// </summary>
public class NetStats : MonoBehaviour
{
    public const int MaxHistory = 600;

    public readonly List<NetSample> History = new();
    public NetSample Latest { get; private set; }
    public event Action<NetSample> SampleTaken;

    private bool initialized;
    private float lastTime;
    private long lastUdpSent, lastUdpRecv, lastTcpSent, lastTcpRecv, lastSnapRecv, lastSnapLost;

    private void Update()
    {
        GameClient c = NetCore.Instance.Client;
        if (c == null) return;

        float now = Time.unscaledTime;
        if (!initialized)
        {
            Baseline(c, now);
            initialized = true;
            return;
        }

        float dt = now - lastTime;
        if (dt < 1f) return;

        long snapRecv = c.SnapshotsReceived - lastSnapRecv;
        long snapLost = c.SnapshotsLost - lastSnapLost;

        var sample = new NetSample
        {
            Time = now,
            TcpPingMs = (float)c.TcpPingMs,
            UdpPingMs = (float)c.UdpPingMs,
            UdpUpBps = (c.UdpBytesSent - lastUdpSent) / dt,
            UdpDownBps = (c.UdpBytesReceived - lastUdpRecv) / dt,
            TcpUpBps = (c.TcpBytesSent - lastTcpSent) / dt,
            TcpDownBps = (c.TcpBytesReceived - lastTcpRecv) / dt,
            LossPercent = snapRecv + snapLost > 0 ? 100f * snapLost / (snapRecv + snapLost) : 0f,
            SnapshotsPerSec = snapRecv / dt,
            SnapshotsReceived = c.SnapshotsReceived,
            SnapshotsLost = c.SnapshotsLost,
        };

        Baseline(c, now);
        Latest = sample;
        History.Add(sample);
        if (History.Count > MaxHistory) History.RemoveAt(0);
        SampleTaken?.Invoke(sample);
    }

    /// <summary>
    /// Écrit tout l'historique dans un fichier CSV (ouvrable dans Excel pour faire les graphiques du rapport).
    /// Retourne le chemin du fichier.
    /// </summary>
    public string ExportCsv()
    {
        string path = Path.Combine(Application.persistentDataPath, "net_stats_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".csv");
        var sb = new StringBuilder();
        sb.AppendLine("temps_s;ping_tcp_ms;ping_udp_ms;udp_envoi_o_s;udp_reception_o_s;tcp_envoi_o_s;tcp_reception_o_s;perte_pct;snapshots_par_s");

        CultureInfo fr = CultureInfo.GetCultureInfo("fr-FR"); // virgule décimale : Excel (français) lit directement
        float t0 = History.Count > 0 ? History[0].Time : 0f;
        foreach (NetSample s in History)
            sb.AppendLine(string.Join(";",
                (s.Time - t0).ToString("F0", fr), s.TcpPingMs.ToString("F1", fr), s.UdpPingMs.ToString("F1", fr),
                s.UdpUpBps.ToString("F0", fr), s.UdpDownBps.ToString("F0", fr),
                s.TcpUpBps.ToString("F0", fr), s.TcpDownBps.ToString("F0", fr),
                s.LossPercent.ToString("F1", fr), s.SnapshotsPerSec.ToString("F1", fr)));

        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        return path;
    }

    private void Baseline(GameClient c, float now)
    {
        lastTime = now;
        lastUdpSent = c.UdpBytesSent; lastUdpRecv = c.UdpBytesReceived;
        lastTcpSent = c.TcpBytesSent; lastTcpRecv = c.TcpBytesReceived;
        lastSnapRecv = c.SnapshotsReceived; lastSnapLost = c.SnapshotsLost;
    }
}
