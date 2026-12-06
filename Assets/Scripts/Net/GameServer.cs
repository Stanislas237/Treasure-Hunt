using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;

namespace TreasureNet
{
    public enum ServerPhase { Lobby, InGame }

    /// <summary>
    /// Le serveur : écoute en TCP (connexions) et en UDP (même numéro de port).
    /// Les threads réseau ne font que RECEVOIR. Toute la logique est traitée dans Poll(),
    /// appelé depuis Update() : on évite ainsi les problèmes de threads.
    ///
    /// Le serveur gère le lobby. C'est LUI qui décide (serveur autoritaire) :
    /// il tient la liste des joueurs et des états "prêt", et il déclenche le début de partie.
    /// </summary>
    public partial class GameServer
    {
        /// <summary>Nombre maximal de joueurs. Modifiable pour les tests de charge (LoadTest).</summary>
        public static int MaxPlayers = 4;

        public const int MinPlayers = 1;

        private class RemotePlayer
        {
            public byte Id;
            public string Name;            // null tant que le Hello n'est pas reçu
            public bool Ready;
            public TcpConnection Tcp;
            public int Token;
            public IPEndPoint UdpEndPoint; // null tant que l'UDP n'est pas enregistré

            // État de jeu accepté par le serveur (J3)
            public bool HasState;
            public float X, Y, Z, Yaw;
            public byte AnimId, AnimSeq;
            public long LastStateMs;
            public int RejectedInARow;
            public long NextCorrectionMs;

            // Contrôle de congestion (J6) : ce joueur reçoit 1 snapshot sur "SnapshotDivisor"
            public int SnapshotDivisor = 1;
            public uint SnapshotTick;      // numéro propre à CE joueur : ses pertes se mesurent sur sa propre suite
            public int GoodFeedbacks;      // comptes-rendus "réseau sain" consécutifs
        }

        // ---- Règles de validation des positions (J3) ----
        // Le joueur déplace son personnage lui-même (option hybride), mais le serveur vérifie
        // que ce qu'il annonce est physiquement possible.
        private const float MaxHorizontalSpeed = GameRules.MoveSpeed;   // vitesse max du jeu (Entity.speed)
        private const float SpeedTolerance = 1.5f;     // marge : diagonales, rafales de paquets
        private const float PositionSlack = 1.0f;      // marge fixe en mètres
        private const float MaxElapsedSec = 3f;        // on ne "pardonne" pas plus de 3 s de silence
        private const float WorldLimitXZ = 100f;       // le monde ne dépasse pas ces bornes
        private const float WorldMinY = -40f, WorldMaxY = 60f;
        private const float RespawnMaxY = -10f;        // on n'accepte une téléportation que si le joueur est tombé sous ce niveau

        private readonly Dictionary<byte, RemotePlayer> players = new();
        private readonly ConcurrentQueue<TcpConnection> pending = new();
        private TcpListener listener;
        private Thread acceptThread;
        private UdpChannel udp;
        private volatile bool running;

        private uint snapshotIndex; // compteur global de snapshots (avant filtrage par joueur)
        private long nextSnapshotMs;

        /// <summary>Nombre de mises à jour de position refusées (pour le HUD et le rapport).</summary>
        public int RejectedUpdates;

        public bool IsRunning => running;
        public ServerPhase Phase { get; private set; } = ServerPhase.Lobby;
        public int PlayerCount => players.Count;

        public void Start(int port)
        {
            listener = new TcpListener(IPAddress.Any, port);
            listener.Start();
            udp = new UdpChannel(port); // TCP et UDP sont deux "espaces" de ports distincts : même numéro possible
            InitSecurity();             // J5 : authentification des datagrammes UDP
            Phase = ServerPhase.Lobby;
            running = true;

            acceptThread = new Thread(AcceptLoop) { IsBackground = true };
            acceptThread.Start();
            NetLog.Log("[Serveur] démarré sur le port " + port + " (TCP" + (NetSecurity.UseTls ? "+TLS" : " sans TLS") + " + UDP authentifié)");
        }

        private void AcceptLoop()
        {
            while (running)
            {
                try
                {
                    TcpClient c = listener.AcceptTcpClient(); // bloque jusqu'à une nouvelle connexion
                    AcceptConnection(c);                      // J5 : négociation TLS dans un thread dédié
                }
                catch
                {
                    if (!running) break;
                    Thread.Sleep(50);
                }
            }
        }

        /// <summary>À appeler à chaque frame (Update) sur le thread principal.</summary>
        public void Poll()
        {
            if (!running) return;

            // 1. Nouvelles connexions
            while (pending.TryDequeue(out TcpConnection conn))
            {
                byte id = FreeId();
                if (id == 0 || Phase != ServerPhase.Lobby)
                {
                    conn.Disconnect(); // partie pleine ou déjà commencée
                    NetLog.Log("[Serveur] connexion refusée");
                    continue;
                }
                players[id] = new RemotePlayer { Id = id, Tcp = conn, Token = NewToken() };
            }

            // 2. Messages TCP de chaque joueur
            List<byte> toRemove = null;
            foreach (RemotePlayer p in players.Values)
            {
                while (p.Tcp.Inbox.TryDequeue(out NetMessage msg))
                {
                    if (!AllowMessage(p)) { p.Tcp.Disconnect(); break; } // J5 : limitation de débit
                    HandleTcp(p, msg);
                }

                if (!p.Tcp.Connected)
                {
                    toRemove ??= new List<byte>();
                    toRemove.Add(p.Id);
                }
            }
            if (toRemove != null)
            {
                foreach (byte leavingId in toRemove)
                {
                    NetLog.Log("[Serveur] joueur " + leavingId + " (" + players[leavingId].Name + ") déconnecté");
                    players[leavingId].Tcp.Disconnect();
                    players.Remove(leavingId);
                    DropSecurityState(leavingId); // J5 : clé UDP et compteurs
                }
                BroadcastLobby();
                CheckStart(); // si les joueurs restants sont tous prêts, la partie peut démarrer
            }

            // 3. Paquets UDP
            while (udp.Inbox.TryDequeue(out UdpPacket packet))
                HandleUdp(packet);

            // 4. Diffusion de l'état du monde (J3)
            if (Phase == ServerPhase.InGame)
                SendSnapshots();

            UpdateGame();
        }

        private void HandleTcp(RemotePlayer p, NetMessage msg)
        {
            switch (msg)
            {
                case HelloMessage hello when p.Name == null: // un seul Hello accepté
                    p.Name = SanitizeName(hello.Name, p.Id);  // J5 : nom nettoyé
                    // Welcome d'abord : TCP garde l'ordre, le client connaît donc son id
                    // avant de recevoir le premier état du lobby.
                    // J5 : le Welcome transporte la clé UDP du joueur (par TLS, donc confidentielle).
                    p.Tcp.Send(new WelcomeMessage { PlayerId = p.Id, Token = p.Token, UdpKey = CreateUdpSession(p.Id) });
                    NetLog.Log("[Serveur] joueur " + p.Id + " = " + p.Name);
                    BroadcastLobby();
                    break;

                case SetReadyMessage ready when p.Name != null && Phase == ServerPhase.Lobby:
                    p.Ready = ready.Ready;
                    BroadcastLobby();
                    CheckStart();
                    break;

                case PingMessage ping when p.Name != null:
                    p.Tcp.Send(new PongMessage { Timestamp = ping.Timestamp });
                    break;

                default: HandleGameMessage(p, msg); break;
            }
        }

        /// <summary>
        /// J5 : tout datagramme arrivé ici a déjà passé l'authentification (MAC valide, compteur jamais vu) :
        /// packet.PlayerId est donc FIABLE. On n'identifie plus le joueur par son adresse IP, qui peut être
        /// usurpée en UDP.
        /// </summary>
        private void HandleUdp(UdpPacket packet)
        {
            if (packet.PlayerId == 0 || !players.TryGetValue(packet.PlayerId, out RemotePlayer sender))
                return;

            // L'adresse UDP d'un joueur peut changer (autre réseau, nouveau port NAT) : comme le datagramme
            // est authentifié, on suit sa dernière adresse sans risque.
            if (!packet.From.Equals(sender.UdpEndPoint))
                sender.UdpEndPoint = packet.From;

            switch (packet.Message)
            {
                case UdpHelloMessage _:
                    udp.Send(new UdpHelloMessage { PlayerId = sender.Id }, packet.From);
                    break;

                case PingMessage ping:
                    udp.Send(new PongMessage { Timestamp = ping.Timestamp }, packet.From);
                    break;

                case PlayerStateMessage state:
                    HandleState(sender, state);
                    break;

                case FeedbackMessage feedback:
                    HandleFeedback(sender, feedback);
                    break;
            }
        }

        // ------------------------------------------------------------ Positions (J3)

        private static bool IsFinite(float f) => !float.IsNaN(f) && !float.IsInfinity(f);

        /// <summary>
        /// Valide une position annoncée par un client. Contrôles, dans l'ordre :
        ///  1. paquet plus récent que le dernier accepté (UDP peut désordonner/dupliquer)
        ///  2. valeurs numériques valides (pas de NaN) et dans les bornes du monde
        ///  3. déplacement horizontal compatible avec la vitesse maximale
        ///  4. téléportation acceptée uniquement après une chute dans le vide
        /// Si un contrôle échoue, la mise à jour est ignorée (les autres joueurs ne voient pas la triche).
        /// </summary>
        private void HandleState(RemotePlayer p, PlayerStateMessage s)
        {
            if (Phase != ServerPhase.InGame) return;

            if (!IsFinite(s.X) || !IsFinite(s.Y) || !IsFinite(s.Z) || !IsFinite(s.Yaw)) return;
            if (Math.Abs(s.X) > WorldLimitXZ || Math.Abs(s.Z) > WorldLimitXZ || s.Y < WorldMinY || s.Y > WorldMaxY)
            {
                Reject(p);
                return;
            }

            long now = NetClock.NowMs;
            if (p.HasState)
            {
                if ((s.Flags & StateFlags.Respawn) != 0)
                {
                    if (p.Y > RespawnMaxY) { Reject(p); return; } // téléportation injustifiée
                }
                else
                {
                    float dt = Math.Min((now - p.LastStateMs) / 1000f, MaxElapsedSec);
                    float dx = s.X - p.X, dz = s.Z - p.Z;
                    float dist = (float)Math.Sqrt(dx * dx + dz * dz);
                    float allowed = MaxHorizontalSpeed * SpeedTolerance * dt + PositionSlack;
                    if (dist > allowed) { Reject(p); return; }
                }
            }

            p.X = s.X; p.Y = s.Y; p.Z = s.Z; p.Yaw = s.Yaw;
            p.AnimId = s.AnimId; p.AnimSeq = s.AnimSeq;
            p.LastStateMs = now;
            p.HasState = true;
            p.RejectedInARow = 0;

            if ((s.Flags & StateFlags.Respawn) != 0)
                OnPlayerRespawned(p);
        }

        private void Reject(RemotePlayer p)
        {
            RejectedUpdates++;
            p.RejectedInARow++;
            long now = NetClock.NowMs;
            // Après 3 refus d'affilée, on ramène le joueur à la dernière position valide.
            // En TCP : cette correction ne doit surtout pas se perdre.
            if (p.RejectedInARow >= 3 && now >= p.NextCorrectionMs)
            {
                p.NextCorrectionMs = now + 500; // pas de rafale de corrections
                p.LastStateMs = now;
                p.Tcp.Send(new CorrectionMessage { X = p.X, Y = p.Y, Z = p.Z });
                NetLog.Log("[Serveur] position refusée pour le joueur " + p.Id + " : correction envoyée");
            }
        }

        /// <summary>
        /// Envoie en UDP un snapshot contenant la position de tous les joueurs.
        /// Fréquence de base réglable (NetConfig.ServerSnapshotRateHz), puis RÉDUITE pour chaque joueur
        /// dont le réseau est congestionné (voir HandleFeedback) : un joueur au diviseur 2 reçoit
        /// un snapshot sur deux, etc.
        /// </summary>
        private void SendSnapshots()
        {
            long now = NetClock.NowMs;
            int interval = 1000 / Math.Max(1, NetConfig.ServerSnapshotRateHz);
            if (nextSnapshotMs == 0) nextSnapshotMs = now;
            if (now < nextSnapshotMs) return;
            nextSnapshotMs += interval;
            if (now - nextSnapshotMs > interval) nextSnapshotMs = now + interval; // rattrapage après un gel

            var snap = new SnapshotMessage();
            foreach (RemotePlayer p in players.Values)
                if (p.HasState)
                    snap.Players.Add(new PlayerSnapshot
                    {
                        Id = p.Id, X = p.X, Y = p.Y, Z = p.Z, Yaw = p.Yaw, AnimId = p.AnimId, AnimSeq = p.AnimSeq
                    });
            if (snap.Players.Count == 0) return;

            snapshotIndex++;
            foreach (RemotePlayer p in players.Values)
            {
                if (p.UdpEndPoint == null) continue;
                if (snapshotIndex % p.SnapshotDivisor != 0) continue; // ce joueur est ralenti : on saute ce snapshot

                // Numéro PROPRE au joueur : s'il voit un trou (3 puis 5), c'est vraiment une perte réseau,
                // pas un snapshot volontairement sauté par le serveur.
                snap.Tick = ++p.SnapshotTick;
                udp.Send(snap, p.UdpEndPoint); // sérialisé immédiatement : on peut réutiliser l'objet
            }
        }

        // ------------------------------------------------------------ Contrôle de congestion (J6)

        private const int MinSnapshotRateHz = 5;     // en dessous, le jeu devient injouable
        private const int LossHighPercent = 5;       // au-delà : réseau jugé congestionné
        private const int LossLowPercent = 1;        // en deçà : réseau jugé sain
        private const int RttHighMs = 300;
        private const int GoodFeedbacksToIncrease = 3;

        /// <summary>
        /// Chaque client envoie une fois par seconde un compte-rendu : "j'ai perdu X % des snapshots,
        /// mon ping est de Y ms". Le serveur adapte alors la cadence de CE client avec la règle AIMD,
        /// la même que celle de TCP :
        ///   - Congestion  : diviser la cadence par 2 (décroissance MULTIPLICATIVE, rapide)
        ///   - Réseau sain : l'augmenter d'un cran après 3 comptes-rendus favorables (croissance ADDITIVE, prudente)
        /// Prudence à la hausse, rapidité à la baisse : c'est ce qui stabilise le réseau.
        /// </summary>
        private void HandleFeedback(RemotePlayer p, FeedbackMessage f)
        {
            int maxDivisor = Math.Max(1, NetConfig.ServerSnapshotRateHz / MinSnapshotRateHz);

            if (f.LossPercent >= LossHighPercent || f.RttMs > RttHighMs)
            {
                p.SnapshotDivisor = Math.Min(maxDivisor, p.SnapshotDivisor * 2);
                p.GoodFeedbacks = 0;
            }
            else if (f.LossPercent <= LossLowPercent)
            {
                if (++p.GoodFeedbacks >= GoodFeedbacksToIncrease && p.SnapshotDivisor > 1)
                {
                    p.SnapshotDivisor--;
                    p.GoodFeedbacks = 0;
                }
            }
            else p.GoodFeedbacks = 0; // zone intermédiaire : on ne change rien
        }

        /// <summary>Simulateur de mauvais réseau sur l'UDP sortant du serveur (démos et mesures).</summary>
        public void SetSimulation(int lossPercent, int delayMs)
        {
            if (udp == null) return;
            udp.SimulatedLossPercent = lossPercent;
            udp.SimulatedDelayMs = delayMs;
        }

        // ------------------------------------------------------------ Lobby

        /// <summary>Envoie à tous les joueurs la liste complète (noms + états "prêt").</summary>
        private void BroadcastLobby()
        {
            var state = new LobbyStateMessage();
            foreach (RemotePlayer p in players.Values)
                if (p.Name != null)
                    state.Players.Add(new LobbyPlayer { Id = p.Id, Name = p.Name, Ready = p.Ready });
            Broadcast(state);
        }

        private void Broadcast(NetMessage m)
        {
            foreach (RemotePlayer p in players.Values)
                if (p.Name != null)
                    p.Tcp.Send(m);
        }

        /// <summary>La partie démarre quand tout le monde est prêt (et qu'il y a assez de joueurs).</summary>
        private void CheckStart()
        {
            if (Phase != ServerPhase.Lobby) return;

            int count = 0;
            foreach (RemotePlayer p in players.Values)
            {
                if (p.Name == null) continue;
                count++;
                if (!p.Ready) return;
            }
            if (count < MinPlayers) return;

            Phase = ServerPhase.InGame;
            snapshotIndex = 0;
            nextSnapshotMs = 0;
            foreach (RemotePlayer p in players.Values)
            {
                p.HasState = false;
                p.SnapshotDivisor = 1;
                p.SnapshotTick = 0;
                p.GoodFeedbacks = 0;
            }
            OnGameStarting();
            Broadcast(new StartGameMessage());
            NetLog.Log("[Serveur] la partie commence avec " + count + " joueur(s)");
        }

        /// <summary>Exclut un joueur (bouton "Disconnect" de l'hôte).</summary>
        public void Kick(byte playerId)
        {
            if (players.TryGetValue(playerId, out RemotePlayer p))
                p.Tcp.Disconnect(); // il sera retiré au prochain Poll()
        }

        /// <summary>Retour au lobby (fin de partie) : tout le monde redevient "pas prêt".</summary>
        public void ReturnToLobby()
        {
            Phase = ServerPhase.Lobby;
            foreach (RemotePlayer p in players.Values) { p.Ready = false; p.HasState = false; }
            BroadcastLobby();
        }

        // ------------------------------------------------------------ Outils

        private RemotePlayer FindByEndPoint(IPEndPoint ep)
        {
            foreach (RemotePlayer p in players.Values)
                if (p.UdpEndPoint != null && p.UdpEndPoint.Equals(ep))
                    return p;
            return null;
        }

        private byte FreeId()
        {
            for (int id = 1; id <= MaxPlayers && id <= 250; id++)
                if (!players.ContainsKey((byte)id)) return (byte)id;
            return 0;
        }

        private static int NewToken()
        {
            byte[] b = new byte[4];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(b); // aléatoire cryptographique
            return BitConverter.ToInt32(b, 0);
        }

        public List<string> Describe()
        {
            var list = new List<string>();
            foreach (RemotePlayer p in players.Values)
                list.Add("#" + p.Id + " " + (p.Name ?? "?") + (p.Ready ? " [prêt]" : "") + "  UDP:" + (p.UdpEndPoint != null ? "OK" : "-"));
            return list;
        }

        public void Stop()
        {
            if (!running) return;
            running = false;
            try { listener.Stop(); } catch { }
            udp?.Close();
            foreach (RemotePlayer p in players.Values) p.Tcp.Disconnect();
            players.Clear();
            ClearSecurityState();
            Phase = ServerPhase.Lobby;
            NetLog.Log("[Serveur] arrêté");
        }
    }
}
