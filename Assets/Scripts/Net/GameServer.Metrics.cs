using System.Text;

namespace TreasureNet
{
    /// <summary>
    /// Mesures du serveur pour le HUD, les tests de charge et le rapport.
    /// </summary>
    public partial class GameServer
    {
        // Octets UDP réels (en-tête de sécurité compris, hors en-têtes IP/UDP du système)
        public long UdpBytesSent => udp != null ? udp.BytesSent : 0;
        public long UdpBytesReceived => udp != null ? udp.BytesReceived : 0;
        public long UdpPacketsSent => udp != null ? udp.PacketsSent : 0;
        public long UdpPacketsReceived => udp != null ? udp.PacketsReceived : 0;

        /// <summary>Cadence de snapshots de chaque joueur, ex. "#1 20/s  #2 10/s" (le #2 est ralenti par la congestion).</summary>
        public string CongestionSummary()
        {
            var sb = new StringBuilder();
            int baseRate = NetConfig.ServerSnapshotRateHz;
            foreach (RemotePlayer p in players.Values)
            {
                if (p.Name == null) continue;
                if (sb.Length > 0) sb.Append("   ");
                sb.Append('#').Append(p.Id).Append(' ').Append(baseRate / p.SnapshotDivisor).Append("/s");
            }
            return sb.ToString();
        }

        /// <summary>Plafond de débit simulé sur l'UDP sortant du serveur (octets/s, 0 = illimité).</summary>
        public void SetBandwidthLimit(int bytesPerSecond)
        {
            if (udp != null) udp.SimulatedBandwidthBps = bytesPerSecond;
        }
    }
}
