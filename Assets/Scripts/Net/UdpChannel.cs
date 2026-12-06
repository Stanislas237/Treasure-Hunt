using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace TreasureNet
{
    public struct UdpPacket
    {
        public IPEndPoint From;
        public NetMessage Message;

        /// <summary>
        /// Joueur authentifié par le MAC du datagramme (0 = pas d'authentification, ex. découverte LAN).
        /// Fiable : il ne peut être renseigné que par un datagramme dont le MAC est valide.
        /// </summary>
        public byte PlayerId;
    }

    /// <summary>
    /// Transforme un datagramme reçu en message. Retourne null pour le rejeter.
    /// "authenticatedPlayerId" = le joueur dont le MAC a été validé.
    /// </summary>
    public delegate NetMessage UdpDecoder(byte[] data, int length, IPEndPoint from, out byte authenticatedPlayerId);

    /// <summary>
    /// Un socket UDP.
    ///
    /// Différences avec TCP : pas de connexion, pas de garantie de livraison, pas d'ordre,
    /// mais aucun délai de retransmission. UDP garde les frontières : 1 envoi = 1 datagramme,
    /// donc pas besoin de préfixer la taille.
    ///
    /// Sécurité : par défaut les messages sont envoyés tels quels (découverte LAN). Pour le jeu,
    /// GameServer et GameClient installent un Encoder (ajoute compteur + MAC) et un Decoder
    /// (vérifie MAC + compteur) : voir UdpSecurity.
    /// </summary>
    public class UdpChannel
    {
        private readonly UdpClient udp;
        private readonly Thread thread;
        private volatile bool running = true;

        public readonly ConcurrentQueue<UdpPacket> Inbox = new();
        public long BytesSent, BytesReceived, PacketsSent, PacketsReceived;

        /// <summary>Datagrammes jetés par le décodeur (MAC faux, rejeu, contenu invalide).</summary>
        public long RejectedDatagrams;

        /// <summary>Si renseigné : fabrique les octets à envoyer. Retourne null pour ne rien envoyer.</summary>
        public volatile Func<NetMessage, IPEndPoint, byte[]> Encoder;

        /// <summary>Si renseigné : vérifie et décode chaque datagramme reçu.</summary>
        public volatile UdpDecoder Decoder;

        // ---- Simulateur de mauvais réseau (pour les démos et les mesures) ----
        // Appliqué à ce qui est ENVOYÉ par ce canal. Ne concerne que l'UDP :
        // TCP retransmet les paquets perdus, on ne peut pas le "casser" en les jetant
        public volatile int SimulatedLossPercent;  // 0 à 100 : % de datagrammes jetés
        public volatile int SimulatedDelayMs;      // retard ajouté à chaque datagramme

        /// <summary>
        /// Plafond de débit simulé, en octets par seconde (0 = illimité). Imite une liaison SATURÉE :
        /// ce qui dépasse le plafond est jeté. Contrairement à la perte aléatoire, la perte dépend ici
        /// du débit envoyé : c'est ce qui permet de démontrer le contrôle de congestion (le serveur
        /// réduit sa cadence, la perte disparaît).
        /// </summary>
        public volatile int SimulatedBandwidthBps;
        private double bucketTokens;
        private long bucketLastMs;

        private struct DelayedSend { public long ReleaseMs; public byte[] Data; public IPEndPoint To; }
        private readonly ConcurrentQueue<DelayedSend> delayed = new();
        private readonly Random rng = new(); // utilisé uniquement depuis le thread principal (Send)

        /// <param name="localPort">Port d'écoute. 0 = le système choisit (pour un client).</param>
        public UdpChannel(int localPort)
        {
            udp = new UdpClient(localPort); // IPv4

            // Windows : sans ceci, un paquet envoyé vers un port fermé fait planter la réception
            // (erreur 10054 "connection reset"). Sur les autres systèmes, on ignore l'erreur.
            try { udp.Client.IOControl((IOControlCode)(-1744830452), new byte[] { 0 }, null); }
            catch { }

            thread = new Thread(ReceiveLoop) { IsBackground = true };
            thread.Start();

            new Thread(DelayLoop) { IsBackground = true }.Start();
        }

        /// <summary>
        /// Autorise l'envoi vers l'adresse de diffusion (255.255.255.255) : un seul paquet
        /// atteint TOUTES les machines du réseau local. Utilisé par la découverte de serveurs.
        /// </summary>
        public void EnableBroadcast()
        {
            udp.EnableBroadcast = true;
        }

        public void Send(NetMessage m, IPEndPoint to)
        {
            if (!running) return;

            int loss = SimulatedLossPercent;
            if (loss > 0 && rng.Next(100) < loss) return; // paquet "perdu" volontairement

            var encoder = Encoder;
            byte[] data = encoder != null ? encoder(m, to) : MessageCodec.Serialize(m);
            if (data == null) return; // pas de clé pour ce destinataire : on n'envoie rien

            int cap = SimulatedBandwidthBps;
            if (cap > 0 && !TakeTokens(data.Length, cap)) return; // liaison saturée : datagramme jeté

            int delay = SimulatedDelayMs;
            if (delay > 0)
            {
                // Le retard est constant : l'ordre des paquets est conservé (file FIFO)
                delayed.Enqueue(new DelayedSend { ReleaseMs = NetClock.NowMs + delay, Data = data, To = to });
                return;
            }
            RawSend(data, to);
        }

        /// <summary>
        /// "Seau à jetons" : le seau se remplit à la vitesse du plafond ; envoyer un datagramme consomme
        /// autant de jetons que d'octets. Seau vide = liaison saturée. Capacité : 250 ms de débit.
        /// </summary>
        private bool TakeTokens(int bytes, int bytesPerSecond)
        {
            long now = NetClock.NowMs;
            double capacity = bytesPerSecond * 0.25;
            if (bucketLastMs == 0) { bucketLastMs = now; bucketTokens = capacity; }

            bucketTokens = Math.Min(capacity, bucketTokens + (now - bucketLastMs) * bytesPerSecond / 1000.0);
            bucketLastMs = now;

            if (bucketTokens < bytes) return false;
            bucketTokens -= bytes;
            return true;
        }

        private void RawSend(byte[] data, IPEndPoint to)
        {
            try
            {
                udp.Send(data, data.Length, to);
                Interlocked.Add(ref BytesSent, data.Length);
                Interlocked.Increment(ref PacketsSent);
            }
            catch { }
        }

        /// <summary>Thread qui libère les datagrammes retardés quand leur heure est venue.</summary>
        private void DelayLoop()
        {
            while (running)
            {
                if (delayed.TryPeek(out DelayedSend d))
                {
                    long wait = d.ReleaseMs - NetClock.NowMs;
                    if (wait <= 0)
                    {
                        delayed.TryDequeue(out d);
                        RawSend(d.Data, d.To);
                    }
                    else Thread.Sleep((int)Math.Min(wait, 2));
                }
                else Thread.Sleep(2);
            }
        }

        private void ReceiveLoop()
        {
            var ep = new IPEndPoint(IPAddress.Any, 0);
            while (running)
            {
                try
                {
                    byte[] data = udp.Receive(ref ep); // bloque jusqu'à l'arrivée d'un datagramme
                    Interlocked.Add(ref BytesReceived, data.Length);
                    Interlocked.Increment(ref PacketsReceived);

                    NetMessage msg;
                    byte authenticatedId = 0;
                    var decoder = Decoder;
                    try
                    {
                        msg = decoder != null
                            ? decoder(data, data.Length, ep, out authenticatedId)
                            : MessageCodec.Deserialize(data, data.Length);
                    }
                    catch
                    {
                        msg = null; // un datagramme piégé ne doit JAMAIS tuer le thread de réception
                    }

                    if (msg != null)
                        Inbox.Enqueue(new UdpPacket { From = new IPEndPoint(ep.Address, ep.Port), Message = msg, PlayerId = authenticatedId });
                    else if (decoder != null)
                        Interlocked.Increment(ref RejectedDatagrams);
                }
                catch (SocketException) { if (!running) break; }
                catch (ObjectDisposedException) { break; }
            }
        }

        public void Close()
        {
            running = false;
            try { udp.Close(); } catch { }
        }
    }
}
