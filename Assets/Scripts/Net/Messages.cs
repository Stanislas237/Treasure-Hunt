using System.Collections.Generic;
using System.IO;

namespace TreasureNet
{
    /// <summary>
    /// Identifiant de chaque type de message. C'est le PREMIER octet de tout message réseau.
    /// </summary>
    public enum MsgType : byte
    {
        // --- J1 ---
        Hello = 1,              // TCP  client -> serveur : "je m'appelle X"
        Welcome = 2,            // TCP  serveur -> client : "ton id est N, ton jeton est T"
        Ping = 3,               // TCP ou UDP : mesure de latence
        Pong = 4,               // TCP ou UDP : réponse au ping
        UdpHello = 5,           // UDP  client -> serveur (puis écho) : enregistre l'adresse UDP
        // --- J2 : lobby ---
        SetReady = 6,           // TCP  client -> serveur : "je suis prêt / plus prêt"
        LobbyState = 7,         // TCP  serveur -> tous : liste des joueurs et de leur état
        StartGame = 8,          // TCP  serveur -> tous : "la partie commence"
        // --- J2 : découverte LAN (UDP broadcast) ---
        DiscoveryRequest = 9,   // UDP  client -> broadcast : "y a-t-il un serveur ?"
        DiscoveryResponse = 10, // UDP  serveur -> client : "oui, voici mon nom et mon port"
        // --- J3 : positions ---
        PlayerState = 11,       // UDP  client -> serveur : ma position, ma rotation, mon animation
        Snapshot = 12,          // UDP  serveur -> clients : la position de TOUS les joueurs
        Correction = 13,        // TCP  serveur -> client : "ta position est invalide, reviens ici"
    }

    /// <summary>
    /// Classe de base d'un message : chaque message sait s'écrire et se relire en binaire.
    /// </summary>
    public abstract class NetMessage
    {
        public abstract MsgType Type { get; }
        public abstract void Write(BinaryWriter w);
        public abstract void Read(BinaryReader r);
    }

    // ------------------------------------------------------------------ J1

    public class HelloMessage : NetMessage
    {
        public string Name = "";
        public override MsgType Type => MsgType.Hello;
        public override void Write(BinaryWriter w) => w.Write(Name);
        public override void Read(BinaryReader r) => Name = r.ReadString();
    }

    public class WelcomeMessage : NetMessage
    {
        public byte PlayerId;
        public int Token; // secret partagé, sert à authentifier le canal UDP
        public override MsgType Type => MsgType.Welcome;
        public override void Write(BinaryWriter w) { w.Write(PlayerId); w.Write(Token); }
        public override void Read(BinaryReader r) { PlayerId = r.ReadByte(); Token = r.ReadInt32(); }
    }

    public class PingMessage : NetMessage
    {
        public long Timestamp; // microsecondes, horloge de L'ÉMETTEUR (il la relira dans le Pong)
        public override MsgType Type => MsgType.Ping;
        public override void Write(BinaryWriter w) => w.Write(Timestamp);
        public override void Read(BinaryReader r) => Timestamp = r.ReadInt64();
    }

    public class PongMessage : NetMessage
    {
        public long Timestamp; // recopie du Ping reçu
        public override MsgType Type => MsgType.Pong;
        public override void Write(BinaryWriter w) => w.Write(Timestamp);
        public override void Read(BinaryReader r) => Timestamp = r.ReadInt64();
    }

    public class UdpHelloMessage : NetMessage
    {
        public byte PlayerId;
        public int Token;
        public override MsgType Type => MsgType.UdpHello;
        public override void Write(BinaryWriter w) { w.Write(PlayerId); w.Write(Token); }
        public override void Read(BinaryReader r) { PlayerId = r.ReadByte(); Token = r.ReadInt32(); }
    }

    // ------------------------------------------------------------------ J2 : lobby

    /// <summary>Un joueur tel qu'il apparaît dans le lobby.</summary>
    public class LobbyPlayer
    {
        public byte Id;
        public string Name = "";
        public bool Ready;
    }

    public class SetReadyMessage : NetMessage
    {
        public bool Ready;
        public override MsgType Type => MsgType.SetReady;
        public override void Write(BinaryWriter w) => w.Write(Ready);
        public override void Read(BinaryReader r) => Ready = r.ReadBoolean();
    }

    /// <summary>
    /// Photo COMPLÈTE du lobby, renvoyée à tous à chaque changement.
    /// Avec 4 joueurs maximum, c'est minuscule, et c'est plus robuste que d'envoyer
    /// des événements isolés ("X est arrivé", "Y est prêt") : un client ne peut pas se désynchroniser.
    /// </summary>
    public class LobbyStateMessage : NetMessage
    {
        private const int MaxPlayersAccepted = 8; // garde-fou contre un message malveillant
        public List<LobbyPlayer> Players = new();

        public override MsgType Type => MsgType.LobbyState;

        public override void Write(BinaryWriter w)
        {
            w.Write((byte)Players.Count);
            foreach (LobbyPlayer p in Players)
            {
                w.Write(p.Id);
                w.Write(p.Name);
                w.Write(p.Ready);
            }
        }

        public override void Read(BinaryReader r)
        {
            int n = r.ReadByte();
            if (n > MaxPlayersAccepted) throw new InvalidDataException("trop de joueurs");
            Players.Clear();
            for (int i = 0; i < n; i++)
                Players.Add(new LobbyPlayer { Id = r.ReadByte(), Name = r.ReadString(), Ready = r.ReadBoolean() });
        }
    }

    public class StartGameMessage : NetMessage
    {
        public override MsgType Type => MsgType.StartGame;
        public override void Write(BinaryWriter w) { }
        public override void Read(BinaryReader r) { }
    }

    // ------------------------------------------------------------------ J2 : découverte

    public class DiscoveryRequestMessage : NetMessage
    {
        public override MsgType Type => MsgType.DiscoveryRequest;
        public override void Write(BinaryWriter w) { }
        public override void Read(BinaryReader r) { }
    }

    public class DiscoveryResponseMessage : NetMessage
    {
        public string HostName = "";
        public int TcpPort;
        public override MsgType Type => MsgType.DiscoveryResponse;
        public override void Write(BinaryWriter w) { w.Write(HostName); w.Write(TcpPort); }
        public override void Read(BinaryReader r) { HostName = r.ReadString(); TcpPort = r.ReadInt32(); }
    }

    // ------------------------------------------------------------------ J3 : positions

    /// <summary>Drapeaux du PlayerStateMessage.</summary>
    public static class StateFlags
    {
        public const byte Respawn = 1; // le joueur vient de se téléporter (chute dans le vide)
    }

    /// <summary>
    /// Envoyé par chaque client, en UDP, 20 fois par seconde environ : "voici où je suis".
    /// Seq = numéro croissant : UDP peut dupliquer ou désordonner les paquets,
    /// le serveur ignore tout paquet dont le numéro n'est pas plus récent que le dernier accepté.
    /// </summary>
    public class PlayerStateMessage : NetMessage
    {
        public uint Seq;
        public float X, Y, Z;
        public float Yaw;     // rotation autour de l'axe vertical (degrés)
        public byte AnimId;   // animation en cours (voir AnimIds côté Unity)
        public byte AnimSeq;  // incrémenté à chaque (re)lancement : permet de rejouer deux fois la même animation
        public byte Flags;

        public override MsgType Type => MsgType.PlayerState;

        public override void Write(BinaryWriter w)
        {
            w.Write(Seq);
            w.Write(X); w.Write(Y); w.Write(Z);
            w.Write(Yaw);
            w.Write(AnimId); w.Write(AnimSeq); w.Write(Flags);
        }

        public override void Read(BinaryReader r)
        {
            Seq = r.ReadUInt32();
            X = r.ReadSingle(); Y = r.ReadSingle(); Z = r.ReadSingle();
            Yaw = r.ReadSingle();
            AnimId = r.ReadByte(); AnimSeq = r.ReadByte(); Flags = r.ReadByte();
        }
    }

    /// <summary>L'état d'un joueur tel que le serveur l'a accepté.</summary>
    public class PlayerSnapshot
    {
        public byte Id;
        public float X, Y, Z;
        public float Yaw;
        public byte AnimId;
        public byte AnimSeq;
    }

    /// <summary>
    /// Envoyé par le serveur à tous les clients, en UDP : la position de tous les joueurs.
    /// Tick = numéro croissant : un client qui voit un trou (3 puis 5) sait qu'un snapshot s'est perdu.
    /// </summary>
    public class SnapshotMessage : NetMessage
    {
        private const int MaxPlayersAccepted = 8;
        public uint Tick;
        public List<PlayerSnapshot> Players = new();

        public override MsgType Type => MsgType.Snapshot;

        public override void Write(BinaryWriter w)
        {
            w.Write(Tick);
            w.Write((byte)Players.Count);
            foreach (PlayerSnapshot p in Players)
            {
                w.Write(p.Id);
                w.Write(p.X); w.Write(p.Y); w.Write(p.Z);
                w.Write(p.Yaw);
                w.Write(p.AnimId); w.Write(p.AnimSeq);
            }
        }

        public override void Read(BinaryReader r)
        {
            Tick = r.ReadUInt32();
            int n = r.ReadByte();
            if (n > MaxPlayersAccepted) throw new InvalidDataException("trop de joueurs");
            Players.Clear();
            for (int i = 0; i < n; i++)
            {
                Players.Add(new PlayerSnapshot
                {
                    Id = r.ReadByte(),
                    X = r.ReadSingle(), Y = r.ReadSingle(), Z = r.ReadSingle(),
                    Yaw = r.ReadSingle(),
                    AnimId = r.ReadByte(), AnimSeq = r.ReadByte(),
                });
            }
        }
    }

    /// <summary>Envoyé en TCP (il ne doit pas se perdre) quand le serveur rejette la position d'un client.</summary>
    public class CorrectionMessage : NetMessage
    {
        public float X, Y, Z;
        public override MsgType Type => MsgType.Correction;
        public override void Write(BinaryWriter w) { w.Write(X); w.Write(Y); w.Write(Z); }
        public override void Read(BinaryReader r) { X = r.ReadSingle(); Y = r.ReadSingle(); Z = r.ReadSingle(); }
    }

    // ------------------------------------------------------------------ Codec

    /// <summary>
    /// Transforme un message en octets (et inversement).
    /// Format : [1 octet de type][contenu du message]
    /// </summary>
    public static class MessageCodec
    {
        public static byte[] Serialize(NetMessage m)
        {
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            w.Write((byte)m.Type);
            m.Write(w);
            w.Flush();
            return ms.ToArray();
        }

        /// <summary>
        /// Retourne null si les données sont invalides : on ne fait JAMAIS confiance
        /// à ce qui arrive du réseau (sécurité).
        /// </summary>
        public static NetMessage Deserialize(byte[] data, int length)
        {
            try
            {
                using var ms = new MemoryStream(data, 0, length);
                using var r = new BinaryReader(ms);
                NetMessage m;
                switch ((MsgType)r.ReadByte())
                {
                    case MsgType.Hello: m = new HelloMessage(); break;
                    case MsgType.Welcome: m = new WelcomeMessage(); break;
                    case MsgType.Ping: m = new PingMessage(); break;
                    case MsgType.Pong: m = new PongMessage(); break;
                    case MsgType.UdpHello: m = new UdpHelloMessage(); break;
                    case MsgType.SetReady: m = new SetReadyMessage(); break;
                    case MsgType.LobbyState: m = new LobbyStateMessage(); break;
                    case MsgType.StartGame: m = new StartGameMessage(); break;
                    case MsgType.DiscoveryRequest: m = new DiscoveryRequestMessage(); break;
                    case MsgType.DiscoveryResponse: m = new DiscoveryResponseMessage(); break;
                    case MsgType.PlayerState: m = new PlayerStateMessage(); break;
                    case MsgType.Snapshot: m = new SnapshotMessage(); break;
                    case MsgType.Correction: m = new CorrectionMessage(); break;
                    default: return null; // type inconnu : on ignore
                }
                m.Read(r);
                return m;
            }
            catch
            {
                return null; // données tronquées ou corrompues
            }
        }
    }
}
