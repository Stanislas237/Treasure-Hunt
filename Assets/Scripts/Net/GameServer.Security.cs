using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace TreasureNet
{
    /// <summary>
    /// Sécurité du serveur :
    ///   1. TLS sur TCP, négocié dans un thread séparé par connexion
    ///   2. authentification des datagrammes UDP (clé par joueur, MAC, compteur anti-rejeu)
    ///   3. durcissement : limitation du débit de messages, nettoyage du nom, nombre de négociations simultanées
    ///
    /// Principe général (à rappeler en soutenance) : le serveur ne fait JAMAIS confiance à ce qui arrive
    /// du réseau. Il vérifie qui parle (authenticité), que le message est intact (intégrité), que ce n'est pas
    /// un doublon (rejeu), que le débit est raisonnable, et que le contenu est plausible (voir HandleState,
    /// HandlePickup, HandleAttack...).
    /// </summary>
    public partial class GameServer
    {
        private const int MaxTcpMessagesPerSecond = 60; // un client normal en envoie quelques-uns par seconde
        private const int MaxPendingHandshakes = 16;    // négociations TLS simultanées (chacune coûte un calcul RSA)

        private class RateCounter
        {
            public long WindowStartMs;
            public int Count;
        }

        private readonly ConcurrentDictionary<byte, UdpSession> udpSessions = new();
        private readonly Dictionary<byte, RateCounter> rates = new();
        private int pendingHandshakes;

        /// <summary>Nombre de clients expulsés pour débit excessif (pour le HUD et le rapport).</summary>
        public int FloodKicks;

        /// <summary>Nombre de datagrammes UDP rejetés par l'authentification. Mis à jour par le thread de réception.</summary>
        public long RejectedDatagrams => udp != null ? udp.RejectedDatagrams : 0;

        // ------------------------------------------------------------ TLS (connexions entrantes)

        /// <summary>
        /// Négocie TLS dans un thread dédié. Si cette négociation se faisait dans le thread d'acceptation,
        /// un client qui se connecte puis se tait la bloquerait, et plus personne ne pourrait se connecter.
        /// </summary>
        private void AcceptConnection(TcpClient client)
        {
            if (Interlocked.Increment(ref pendingHandshakes) > MaxPendingHandshakes)
            {
                Interlocked.Decrement(ref pendingHandshakes);
                NetLog.Log("[Serveur] trop de négociations TLS simultanées : connexion refusée (le client doit réessayer)");
                try { client.Close(); } catch { }
                return;
            }

            new Thread(() =>
            {
                try
                {
                    Stream stream = NetSecurity.WrapServer(client); // TLS (ou flux brut avec -notls)
                    var conn = new TcpConnection(client, stream);
                    conn.StartReading();
                    pending.Enqueue(conn);
                }
                catch (Exception e)
                {
                    NetLog.Log("[Serveur] négociation refusée : " + e.Message);
                    try { client.Close(); } catch { }
                }
                finally
                {
                    Interlocked.Decrement(ref pendingHandshakes);
                }
            }) { IsBackground = true }.Start();
        }

        // ------------------------------------------------------------ UDP authentifié

        private void InitSecurity()
        {
            udp.Encoder = EncodeForPlayer;
            udp.Decoder = DecodeFromPlayer;
        }

        /// <summary>Crée la clé UDP d'un joueur. Elle lui est transmise dans le Welcome, donc par TLS.</summary>
        private byte[] CreateUdpSession(byte playerId)
        {
            byte[] key = UdpSession.NewKey();
            udpSessions[playerId] = new UdpSession(key);
            return key;
        }

        /// <summary>Appelé par le thread principal avant l'envoi : ajoute compteur et MAC.</summary>
        private byte[] EncodeForPlayer(NetMessage message, IPEndPoint to)
        {
            RemotePlayer player = FindByEndPoint(to);
            if (player == null || !udpSessions.TryGetValue(player.Id, out UdpSession session))
                return null; // destinataire inconnu : on n'envoie rien
            return UdpSecurity.SealFromServer(MessageCodec.Serialize(message), session);
        }

        /// <summary>
        /// Appelé par le thread de RÉCEPTION pour chaque datagramme. Un datagramme dont le MAC est faux,
        /// ou dont le compteur a déjà été vu, n'atteint jamais la logique du jeu.
        /// </summary>
        private NetMessage DecodeFromPlayer(byte[] data, int length, IPEndPoint from, out byte playerId)
        {
            return UdpSecurity.OpenFromClient(data, length,
                id => udpSessions.TryGetValue(id, out UdpSession s) ? s : null, out playerId);
        }

        // ------------------------------------------------------------ Durcissement

        /// <summary>
        /// Limite le nombre de messages TCP par seconde et par joueur. Un client qui inonde le serveur
        /// (bug ou attaque) est expulsé au lieu de le ralentir pour tout le monde.
        /// </summary>
        private bool AllowMessage(RemotePlayer p)
        {
            long now = NetClock.NowMs;
            if (!rates.TryGetValue(p.Id, out RateCounter rate))
                rates[p.Id] = rate = new RateCounter { WindowStartMs = now };

            if (now - rate.WindowStartMs >= 1000)
            {
                rate.WindowStartMs = now;
                rate.Count = 0;
            }

            if (++rate.Count > MaxTcpMessagesPerSecond)
            {
                FloodKicks++;
                NetLog.Log("[Serveur] joueur " + p.Id + " expulsé : trop de messages (" + rate.Count + "/s)");
                return false;
            }
            return true;
        }

        /// <summary>
        /// Nettoie le nom reçu : 16 caractères maximum, sans caractères de contrôle et sans "&lt;" ni "&gt;".
        /// Sans cela, un joueur pourrait injecter des balises TextMeshPro (&lt;size=500&gt;...) dans son nom
        /// et déformer l'écran de tous les autres.
        /// </summary>
        private static string SanitizeName(string raw, byte playerId)
        {
            var sb = new StringBuilder();
            foreach (char c in raw ?? "")
            {
                if (sb.Length >= 16) break;
                if (char.IsControl(c) || c == '<' || c == '>') continue;
                sb.Append(c);
            }
            string name = sb.ToString().Trim();
            return name.Length == 0 ? "Joueur" + playerId : name;
        }

        private void DropSecurityState(byte playerId)
        {
            udpSessions.TryRemove(playerId, out _);
            rates.Remove(playerId);
        }

        private void ClearSecurityState()
        {
            udpSessions.Clear();
            rates.Clear();
        }
    }
}
