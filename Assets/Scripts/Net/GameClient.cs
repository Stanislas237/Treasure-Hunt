using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace TreasureNet
{
    public enum ClientStatus { Disconnected, Connecting, Connected, Failed }

    /// <summary>
    /// Le client. Déroulement de la connexion :
    ///   1. connexion TCP, négociation TLS (le certificat du serveur doit être celui qu'on attend),
    ///      puis envoi de Hello(nom)
    ///   2. réception de Welcome(id, jeton, clé UDP) : la clé UDP arrive par le canal chiffré
    ///   3. envoi de UdpHello(id, jeton) en UDP (authentifié), répété jusqu'à l'écho du serveur
    ///      (UDP peut perdre un paquet, donc on réessaie)
    ///   4. ensuite, ping TCP et ping UDP toutes les secondes
    ///
    /// J2 : le client reçoit l'état du lobby et la commande de démarrage.
    /// Les événements (LobbyChanged, GameStarted, Disconnected) sont déclenchés dans Poll(),
    /// donc sur le thread principal de Unity : on peut y toucher à l'interface sans risque.
    /// </summary>
    public partial class GameClient
    {
        public volatile ClientStatus Status = ClientStatus.Disconnected;
        public byte PlayerId;
        public bool UdpReady;
        public bool InGame;
        public double TcpPingMs = -1, UdpPingMs = -1;

        /// <summary>Dernier état du lobby reçu du serveur.</summary>
        public List<LobbyPlayer> Lobby = new();

        public event Action LobbyChanged;
        public event Action GameStarted;
        public event Action Disconnected;

        /// <summary>Un nouveau snapshot (position de tous les joueurs) est arrivé.</summary>
        public event Action<SnapshotMessage> SnapshotReceived;

        /// <summary>Le serveur a refusé notre position : x, y, z = où revenir.</summary>
        public event Action<float, float, float> CorrectionReceived;

        // Mesure de la perte de paquets UDP : un trou dans les numéros de snapshot = paquet perdu
        public long SnapshotsReceived, SnapshotsLost;
        private uint lastSnapshotTick;

        // Compte-rendu envoyé au serveur pour le contrôle de congestion (J6)
        private long lastFeedbackMs, feedbackReceived, feedbackLost, gameStartedMs;

        private volatile TcpConnection tcp;
        private volatile UdpChannel udp;
        private IPEndPoint serverUdp;
        private int token;
        private bool welcomed;
        private long lastUdpHelloMs, lastPingMs;

        // Statistiques (affichées par NetTest, utiles pour le jalon J5)
        public long TcpBytesSent => tcp != null ? tcp.BytesSent : 0;
        public long TcpBytesReceived => tcp != null ? tcp.BytesReceived : 0;
        public long UdpBytesSent => udp != null ? udp.BytesSent : 0;
        public long UdpBytesReceived => udp != null ? udp.BytesReceived : 0;

        /// <summary>Datagrammes UDP reçus mais rejetés par l'authentification (MAC faux, rejeu).</summary>
        public long UdpRejected => udp != null ? udp.RejectedDatagrams : 0;

        public void Connect(string host, int port, string playerName)
        {
            Status = ClientStatus.Connecting;
            // La connexion est faite dans un thread : TcpClient.Connect bloquerait Unity (jeu gelé).
            new Thread(() =>
            {
                try
                {
                    var c = new TcpClient(AddressFamily.InterNetwork); // IPv4 (évite les surprises avec "localhost")
                    var task = c.ConnectAsync(host, port);
                    if (!task.Wait(3000)) { c.Close(); Status = ClientStatus.Failed; return; }

                    // J5 : négociation TLS ; lève une exception si le certificat n'est pas celui attendu
                    var conn = new TcpConnection(c, NetSecurity.WrapClient(c));
                    conn.StartReading();
                    serverUdp = new IPEndPoint(((IPEndPoint)c.Client.RemoteEndPoint).Address, port);
                    udp = new UdpChannel(0);
                    conn.Send(new HelloMessage { Name = playerName });
                    tcp = conn; // publié en dernier : Poll() ne l'utilise qu'une fois tout prêt
                }
                catch (Exception e)
                {
                    NetLog.Log("[Client] connexion impossible : " + e.Message);
                    Status = ClientStatus.Failed;
                }
            }) { IsBackground = true }.Start();
        }

        /// <summary>Demande au serveur de nous marquer prêt (ou plus prêt).</summary>
        public void SetReady(bool ready)
        {
            tcp?.Send(new SetReadyMessage { Ready = ready });
        }

        /// <summary>
        /// Envoie notre position au serveur (UDP). Sans effet tant que le canal UDP n'est pas établi.
        /// </summary>
        public void SendPlayerState(float x, float y, float z, float yaw, byte animId, byte animSeq, byte flags)
        {
            if (!UdpReady || udp == null) return;
            udp.Send(new PlayerStateMessage
            {
                X = x, Y = y, Z = z, Yaw = yaw,
                AnimId = animId, AnimSeq = animSeq, Flags = flags
            }, serverUdp);
        }

        /// <summary>Simulateur de mauvais réseau sur l'UDP sortant du client (démos et mesures).</summary>
        public void SetSimulation(int lossPercent, int delayMs)
        {
            if (udp == null) return;
            udp.SimulatedLossPercent = lossPercent;
            udp.SimulatedDelayMs = delayMs;
        }

        /// <summary>À appeler à chaque frame (Update) sur le thread principal.</summary>
        public void Poll()
        {
            TcpConnection t = tcp;
            UdpChannel u = udp;
            if (t == null || u == null) return;

            while (t.Inbox.TryDequeue(out NetMessage msg))
            {
                switch (msg)
                {
                    case WelcomeMessage w:
                        PlayerId = w.PlayerId;
                        token = w.Token;
                        SetupUdpSecurity(w); // J5 : à partir de maintenant, tous les datagrammes sont authentifiés
                        welcomed = true;
                        Status = ClientStatus.Connected;
                        NetLog.Log("[Client] connecté, id = " + PlayerId);
                        break;
                    case PongMessage p:
                        TcpPingMs = (NetClock.NowUs - p.Timestamp) / 1000.0;
                        break;
                    case LobbyStateMessage l:
                        Lobby = l.Players;
                        LobbyChanged?.Invoke();
                        break;
                    case CorrectionMessage c:
                        NetLog.Log("[Client] position corrigée par le serveur");
                        CorrectionReceived?.Invoke(c.X, c.Y, c.Z);
                        break;
                    case StartGameMessage _:
                        InGame = true;
                        lastSnapshotTick = 0;
                        SnapshotsReceived = SnapshotsLost = 0;
                        feedbackReceived = feedbackLost = 0;
                        gameStartedMs = NetClock.NowMs;
                        NetLog.Log("[Client] la partie commence");
                        GameStarted?.Invoke();
                        break;
                    default: HandleGameMessage(msg); break;
                }
            }

            while (u.Inbox.TryDequeue(out UdpPacket packet))
            {
                switch (packet.Message)
                {
                    case UdpHelloMessage _:
                        if (!UdpReady)
                            NetLog.Log("[Client] canal UDP établi");
                        UdpReady = true;
                        break;
                    case PongMessage p:
                        UdpPingMs = (NetClock.NowUs - p.Timestamp) / 1000.0;
                        break;
                    case SnapshotMessage snap:
                        // UDP peut désordonner : on ignore un snapshot plus ancien que le dernier reçu
                        if (snap.Tick <= lastSnapshotTick) break;
                        if (lastSnapshotTick != 0) SnapshotsLost += snap.Tick - lastSnapshotTick - 1;
                        lastSnapshotTick = snap.Tick;
                        SnapshotsReceived++;
                        SnapshotReceived?.Invoke(snap);
                        break;
                }
            }

            if (!t.Connected && (Status == ClientStatus.Connected || Status == ClientStatus.Connecting))
            {
                Status = ClientStatus.Disconnected;
                NetLog.Log("[Client] connexion perdue");
                Disconnected?.Invoke();
                return;
            }
            if (!welcomed) return;

            long now = NetClock.NowMs;

            // Enregistrement UDP : on réessaie toutes les 500 ms tant qu'il n'est pas confirmé
            if (!UdpReady && now - lastUdpHelloMs > 500)
            {
                lastUdpHelloMs = now;
                u.Send(new UdpHelloMessage { PlayerId = PlayerId, Token = token }, serverUdp);
            }

            // Ping toutes les secondes, sur les DEUX canaux, pour les comparer
            if (now - lastPingMs > 1000)
            {
                lastPingMs = now;
                t.Send(new PingMessage { Timestamp = NetClock.NowUs });
                if (UdpReady) u.Send(new PingMessage { Timestamp = NetClock.NowUs }, serverUdp);
            }

            // J6 : une fois par seconde, on dit au serveur comment se passe la réception.
            // Il en déduit s'il doit ralentir (congestion) ou accélérer notre cadence de snapshots.
            if (InGame && UdpReady && now - lastFeedbackMs > 1000)
            {
                lastFeedbackMs = now;
                long received = SnapshotsReceived - feedbackReceived;
                long lost = SnapshotsLost - feedbackLost;
                feedbackReceived = SnapshotsReceived;
                feedbackLost = SnapshotsLost;

                int lossPercent = received + lost > 0 ? (int)(100 * lost / (received + lost)) : 0;
                if (received == 0 && lost == 0 && now - gameStartedMs > 3000)
                    lossPercent = 100; // plus rien ne nous parvient depuis 1 s : coupure totale

                u.Send(new FeedbackMessage
                {
                    LossPercent = (byte)Math.Min(100, lossPercent),
                    RttMs = (ushort)Math.Max(0.0, Math.Min(65535.0, UdpPingMs)),
                }, serverUdp);
            }
        }

        public void Stop()
        {
            tcp?.Disconnect();
            udp?.Close();
            Status = ClientStatus.Disconnected;
        }
    }
}
