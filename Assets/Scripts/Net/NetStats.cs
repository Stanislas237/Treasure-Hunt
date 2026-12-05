using System;
using System.Collections.Generic;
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
    public long SnapshotsReceived, SnapshotsLost; // cumul depuis le début de la partie
}

/// <summary>
/// Prend une mesure par seconde, même quand le panneau est fermé, et garde les 10 dernières minutes.
/// Le HUD l'affiche ; l'export CSV du jalon suivant s'abonnera à SampleTaken.
/// </summary>
public class NetStats : MonoBehaviour
{
    public const int MaxHistory = 600;

    public readonly List<NetSample> History = new List<NetSample>();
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
            SnapshotsReceived = c.SnapshotsReceived,
            SnapshotsLost = c.SnapshotsLost,
        };

        Baseline(c, now);
        Latest = sample;
        History.Add(sample);
        if (History.Count > MaxHistory) History.RemoveAt(0);
        SampleTaken?.Invoke(sample);
    }

    private void Baseline(GameClient c, float now)
    {
        lastTime = now;
        lastUdpSent = c.UdpBytesSent; lastUdpRecv = c.UdpBytesReceived;
        lastTcpSent = c.TcpBytesSent; lastTcpRecv = c.TcpBytesReceived;
        lastSnapRecv = c.SnapshotsReceived; lastSnapLost = c.SnapshotsLost;
    }
}
