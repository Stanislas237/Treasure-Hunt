using System.Collections.Generic;
using System.IO;

namespace TreasureNet
{
    /// <summary>
    /// Identifiant de chaque type de message. C'est le PREMIER octet de tout message réseau.
    /// </summary>
    public enum MsgType : byte
    {
        // --- Tests de Validité Réseau ---
        Hello = 1,              // TCP  client -> serveur : "je m'appelle X"
        Welcome = 2,            // TCP  serveur -> client : "ton id est N, ton jeton est T"
        Ping = 3,               // TCP ou UDP : mesure de latence
        Pong = 4,               // TCP ou UDP : réponse au ping
        UdpHello = 5,           // UDP  client -> serveur (puis écho) : enregistre l'adresse UDP

        // --- Messages de lobby ---
        SetReady = 6,           // TCP  client -> serveur : "je suis prêt / plus prêt"
        LobbyState = 7,         // TCP  serveur -> tous : liste des joueurs et de leur état
        StartGame = 8,          // TCP  serveur -> tous : "la partie commence"

        // --- Messages de découverte LAN (UDP broadcast) ---
        DiscoveryRequest = 9,   // UDP  client -> broadcast : "y a-t-il un serveur ?"
        DiscoveryResponse = 10, // UDP  serveur -> client : "oui, voici mon nom et mon port"
        
        // --- Messages de positions ---
        PlayerState = 11,       // UDP  client -> serveur : ma position, ma rotation, mon animation
        Snapshot = 12,          // UDP  serveur -> clients : la position de TOUS les joueurs
        Correction = 13,        // TCP  serveur -> client : "ta position est invalide, reviens ici"

        // --- Messages de jeu ---
        // Tous passent par TCP : un événement de jeu (ramassage, score, fin de partie) ne doit jamais se perdre.
        SceneReady = 14,        // client -> serveur : "ma scène de jeu est chargée"
        TimeSync = 15,          // serveur -> clients : temps restant
        SpawnItem = 16,         // serveur -> clients : une pièce / un trésor apparaît
        PickupRequest = 17,     // client -> serveur : "je touche cet objet"
        ItemTaken = 18,         // serveur -> clients : "cet objet a été ramassé par X"
        Stats = 19,             // serveur -> clients : points, arme, pièges de chaque joueur
        GameOver = 20,          // serveur -> clients : fin de partie

        // --- Messages de combat, flèches, pièges ---
        AttackRequest = 21,     // client -> serveur : "j'attaque" (épée ou poing)
        FireArrowRequest = 22,  // client -> serveur : "je tire une flèche"
        ThrowTrapRequest = 23,  // client -> serveur : "je pose un piège"
        Hit = 24,               // serveur -> clients : "X a touché Y"
        SpawnArrow = 25,        // serveur -> clients : une flèche part
        RemoveArrow = 26,       // serveur -> clients : la flèche disparaît

        // --- Messages de feedback réseau (support de la congestion et optimisations) ---
        Feedback = 27,          // UDP  client -> serveur : compte-rendu de réception (congestion)

    }

    /// <summary>
    /// Classe de base d'un message : chaque message sait s'écrire et se relire en binaire.
    /// </summary>
    public abstract class NetMessage
    {
        protected const int MaxPlayersAccepted = 64; // garde-fou contre un message malveillant

        public abstract MsgType Type { get; }
        public virtual void Write(BinaryWriter w) { }
        public virtual void Read(BinaryReader r) { }
    }

    // ------------------------------------------------------------------ Tests de validité réseau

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
        public int Token;                       // secret partagé, sert à authentifier le canal UDP
        public byte[] UdpKey = new byte[0];     // clé secrète UDP, transmise par le canal TLS
        public override MsgType Type => MsgType.Welcome;

        public override void Write(BinaryWriter w)
        {
            w.Write(PlayerId); w.Write(Token);
            w.Write((byte)UdpKey.Length); w.Write(UdpKey);
        }

        public override void Read(BinaryReader r)
        {
            PlayerId = r.ReadByte(); Token = r.ReadInt32();
            UdpKey = r.ReadBytes(r.ReadByte());
        }
    }

    public abstract class PingPongMessage : NetMessage
    {
        public long Timestamp; // microsecondes, horloge de L'ÉMETTEUR (il la relira dans le Pong)
        public override void Write(BinaryWriter w) => w.Write(Timestamp);
        public override void Read(BinaryReader r) => Timestamp = r.ReadInt64();
    }

    public class PingMessage : PingPongMessage
    {
        public override MsgType Type => MsgType.Ping;
    }

    public class PongMessage : PingPongMessage
    {
        public override MsgType Type => MsgType.Pong;
    }

    public class UdpHelloMessage : NetMessage
    {
        public byte PlayerId;
        public int Token;
        public override MsgType Type => MsgType.UdpHello;
        public override void Write(BinaryWriter w) { w.Write(PlayerId); w.Write(Token); }
        public override void Read(BinaryReader r) { PlayerId = r.ReadByte(); Token = r.ReadInt32(); }
    }

    // ------------------------------------------------------------------ Messages de lobby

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
            if (n > MaxPlayersAccepted) 
                throw new InvalidDataException("trop de joueurs");
            Players.Clear();
            for (int i = 0; i < n; i++)
                Players.Add(new LobbyPlayer { 
                    Id = r.ReadByte(), 
                    Name = r.ReadString(), 
                    Ready = r.ReadBoolean() 
                });
        }
    }

    public class StartGameMessage : NetMessage
    {
        public override MsgType Type => MsgType.StartGame;
    }

    // ------------------------------------------------------------------ J2 : découverte

    public class DiscoveryRequestMessage : NetMessage
    {
        public override MsgType Type => MsgType.DiscoveryRequest;
    }

    public class DiscoveryResponseMessage : NetMessage
    {
        public string HostName = "";
        public int TcpPort;
        public override MsgType Type => MsgType.DiscoveryResponse;
        public override void Write(BinaryWriter w) { w.Write(HostName); w.Write(TcpPort); }
        public override void Read(BinaryReader r) { HostName = r.ReadString(); TcpPort = r.ReadInt32(); }
    }

    // ------------------------------------------------------------------ Messages de positions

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
        public float X, Y, Z;
        public float Yaw;     // degrés ; transmis sur 1 octet (pas de 1,4°)
        public byte AnimId;   // animation en cours (voir AnimIds côté Unity)
        public byte AnimSeq;  // incrémenté à chaque (re)lancement : permet de rejouer deux fois la même animation
        public byte Flags;

        public override MsgType Type => MsgType.PlayerState;

        public override void Write(BinaryWriter w)
        {
            w.Write(Quant.PositionToShort(X));
            w.Write(Quant.PositionToShort(Y));
            w.Write(Quant.PositionToShort(Z));
            w.Write(Quant.YawToByte(Yaw));
            w.Write(AnimId); w.Write(AnimSeq); w.Write(Flags);
        }

        public override void Read(BinaryReader r)
        {
            X = Quant.ShortToPosition(r.ReadInt16());
            Y = Quant.ShortToPosition(r.ReadInt16());
            Z = Quant.ShortToPosition(r.ReadInt16());
            Yaw = Quant.ByteToYaw(r.ReadByte());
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
                w.Write(Quant.PositionToShort(p.X));
                w.Write(Quant.PositionToShort(p.Y));
                w.Write(Quant.PositionToShort(p.Z));
                w.Write(Quant.YawToByte(p.Yaw));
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
                    X = Quant.ShortToPosition(r.ReadInt16()),
                    Y = Quant.ShortToPosition(r.ReadInt16()),
                    Z = Quant.ShortToPosition(r.ReadInt16()),
                    Yaw = Quant.ByteToYaw(r.ReadByte()),
                    AnimId = r.ReadByte(),
                    AnimSeq = r.ReadByte(),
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

    // ------------------------------------------------------------------ Messages de jeu

    public class SceneReadyMessage : NetMessage
    {
        public override MsgType Type => MsgType.SceneReady;
    }

    public class TimeSyncMessage : NetMessage
    {
        public int TimeLeftMs;
        public override MsgType Type => MsgType.TimeSync;
        public override void Write(BinaryWriter w) => w.Write(TimeLeftMs);
        public override void Read(BinaryReader r) => TimeLeftMs = r.ReadInt32();
    }

    public static class ItemKind
    {
        public const byte Coin = 0;
        public const byte Treasure = 1;
        public const byte Mud = 2;      // piège de boue posé par un joueur
        public const byte Spike = 3;    // piège à pointes posé par un joueur
    }

    public class SpawnItemMessage : NetMessage
    {
        public ushort ItemId;
        public byte Kind;
        public float X, Y, Z; // la hauteur est trouvée par chaque client (lancer de rayon vers le sol)
        public override MsgType Type => MsgType.SpawnItem;
        public override void Write(BinaryWriter w) { w.Write(ItemId); w.Write(Kind); w.Write(X); w.Write(Y); w.Write(Z); }
        public override void Read(BinaryReader r) { ItemId = r.ReadUInt16(); Kind = r.ReadByte(); X = r.ReadSingle(); Y = r.ReadSingle(); Z = r.ReadSingle(); }
    }

    public class PickupRequestMessage : NetMessage
    {
        public ushort ItemId;
        public override MsgType Type => MsgType.PickupRequest;
        public override void Write(BinaryWriter w) => w.Write(ItemId);
        public override void Read(BinaryReader r) => ItemId = r.ReadUInt16();
    }

    public class ItemTakenMessage : NetMessage
    {
        public ushort ItemId;
        public byte ByPlayer;
        public override MsgType Type => MsgType.ItemTaken;
        public override void Write(BinaryWriter w) { w.Write(ItemId); w.Write(ByPlayer); }
        public override void Read(BinaryReader r) { ItemId = r.ReadUInt16(); ByPlayer = r.ReadByte(); }
    }

    public static class WeaponId
    {
        public const byte None = 0;
        public const byte Sword = 1;
        public const byte Bow = 2;
    }

    /// <summary>État de jeu d'un joueur, décidé par le serveur.</summary>
    public class PlayerStats
    {
        public byte Id;
        public int Points;
        public byte Weapon;
        public byte Mud;
        public byte Spike;
    }

    /// <summary>
    /// Photo COMPLÈTE des états de tous les joueurs, envoyée à chaque changement (comme le lobby).
    /// Remplace les SyncVar de Mirror : un client ne peut pas se désynchroniser.
    /// </summary>
    public class StatsMessage : NetMessage
    {
        public List<PlayerStats> Players = new();

        public override MsgType Type => MsgType.Stats;

        public override void Write(BinaryWriter w)
        {
            w.Write((byte)Players.Count);
            foreach (PlayerStats p in Players)
            {
                w.Write(p.Id); w.Write(p.Points); w.Write(p.Weapon); w.Write(p.Mud); w.Write(p.Spike);
            }
        }

        public override void Read(BinaryReader r)
        {
            int n = r.ReadByte();
            if (n > MaxPlayersAccepted) throw new InvalidDataException("trop de joueurs");
            Players.Clear();
            for (int i = 0; i < n; i++)
                Players.Add(new PlayerStats
                {
                    Id = r.ReadByte(),
                    Points = r.ReadInt32(),
                    Weapon = r.ReadByte(),
                    Mud = r.ReadByte(),
                    Spike = r.ReadByte()
                });
        }
    }

    public class GameOverMessage : NetMessage
    {
        public override MsgType Type => MsgType.GameOver;
    }


    // ------------------------------------------------------------------ Messages de combat, flèches, pièges

    public static class AttackKind
    {
        public const byte Sword = 0;
        public const byte Punch = 1;
    }


    /// <summary>
    /// "J'attaque." Le client n'envoie QUE le type d'attaque : qui est touché, et combien de points
    /// sont volés, c'est le serveur qui le calcule à partir des positions qu'il connaît.
    /// </summary>
    public class AttackRequestMessage : NetMessage
    {
        public byte Kind; // AttackKind
        public override MsgType Type => MsgType.AttackRequest;
        public override void Write(BinaryWriter w) => w.Write(Kind);
        public override void Read(BinaryReader r) => Kind = r.ReadByte();
    }

    /// <summary>"Je tire." Ni position ni direction : le serveur utilise celles qu'il a validées.</summary>
    public class FireArrowRequestMessage : NetMessage
    {
        public override MsgType Type => MsgType.FireArrowRequest;
    }

    public static class TrapKind
    {
        public const byte Mud = 0;
        public const byte Spike = 1;
    }

    public class ThrowTrapRequestMessage : NetMessage
    {
        public byte Kind; // TrapKind
        public override MsgType Type => MsgType.ThrowTrapRequest;
        public override void Write(BinaryWriter w) => w.Write(Kind);
        public override void Read(BinaryReader r) => Kind = r.ReadByte();
    }

    /// <summary>Résultat d'une attaque : la cible subit un coup (Damage points perdus, 0 possible = simple étourdissement).</summary>
    public class HitMessage : NetMessage
    {
        public byte Attacker, Target, Damage;
        public override MsgType Type => MsgType.Hit;
        public override void Write(BinaryWriter w) { w.Write(Attacker); w.Write(Target); w.Write(Damage); }
        public override void Read(BinaryReader r) { Attacker = r.ReadByte(); Target = r.ReadByte(); Damage = r.ReadByte(); }
    }

    /// <summary>
    /// Une flèche part. Le serveur la simule (position, collisions). Les clients n'en affichent
    /// qu'une image : elle avance en ligne droite jusqu'à ce que le serveur la retire.
    /// </summary>
    public class SpawnArrowMessage : NetMessage
    {
        public ushort ArrowId;
        public byte Owner;
        public float X, Y, Z;     // départ
        public float Dx, Dy, Dz;  // direction (vecteur unitaire)
        public override MsgType Type => MsgType.SpawnArrow;
        public override void Write(BinaryWriter w)
        {
            w.Write(ArrowId); w.Write(Owner);
            w.Write(X); w.Write(Y); w.Write(Z);
            w.Write(Dx); w.Write(Dy); w.Write(Dz);
        }
        public override void Read(BinaryReader r)
        {
            ArrowId = r.ReadUInt16(); Owner = r.ReadByte();
            X = r.ReadSingle(); Y = r.ReadSingle(); Z = r.ReadSingle();
            Dx = r.ReadSingle(); Dy = r.ReadSingle(); Dz = r.ReadSingle();
        }
    }

    public class RemoveArrowMessage : NetMessage
    {
        public ushort ArrowId;
        public override MsgType Type => MsgType.RemoveArrow;
        public override void Write(BinaryWriter w) => w.Write(ArrowId);
        public override void Read(BinaryReader r) => ArrowId = r.ReadUInt16();
    }


    // ------------------------------------------------------------------ Messages de feedback réseau

    /// <summary>
    /// Compte-rendu envoyé chaque seconde par le client au serveur : "j'ai perdu X % des snapshots,
    /// mon ping est de Y ms". Le serveur s'en sert pour adapter sa cadence d'envoi (voir HandleFeedback).
    /// </summary>
    public class FeedbackMessage : NetMessage
    {
        public byte LossPercent;
        public ushort RttMs;
        public override MsgType Type => MsgType.Feedback;
        public override void Write(BinaryWriter w) { w.Write(LossPercent); w.Write(RttMs); }
        public override void Read(BinaryReader r) { LossPercent = r.ReadByte(); RttMs = r.ReadUInt16(); }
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
                NetMessage m = (MsgType)r.ReadByte() switch
                {
                    MsgType.Hello => m = new HelloMessage(),
                    MsgType.Welcome => m = new WelcomeMessage(),
                    MsgType.Ping => m = new PingMessage(),
                    MsgType.Pong => m = new PongMessage(),
                    MsgType.UdpHello => m = new UdpHelloMessage(),
                    MsgType.SetReady => m = new SetReadyMessage(),
                    MsgType.LobbyState => m = new LobbyStateMessage(),
                    MsgType.StartGame => m = new StartGameMessage(),
                    MsgType.DiscoveryRequest => m = new DiscoveryRequestMessage(),
                    MsgType.DiscoveryResponse => m = new DiscoveryResponseMessage(),
                    MsgType.PlayerState => m = new PlayerStateMessage(),
                    MsgType.Snapshot => m = new SnapshotMessage(),
                    MsgType.Correction => m = new CorrectionMessage(),
                    MsgType.SceneReady => new SceneReadyMessage(),
                    MsgType.TimeSync => new TimeSyncMessage(),
                    MsgType.SpawnItem => new SpawnItemMessage(),
                    MsgType.PickupRequest => new PickupRequestMessage(),
                    MsgType.ItemTaken => new ItemTakenMessage(),
                    MsgType.Stats => new StatsMessage(),
                    MsgType.GameOver => new GameOverMessage(),
                    MsgType.AttackRequest => new AttackRequestMessage(),
                    MsgType.FireArrowRequest => new FireArrowRequestMessage(),
                    MsgType.ThrowTrapRequest => new ThrowTrapRequestMessage(),
                    MsgType.Hit => new HitMessage(),
                    MsgType.SpawnArrow => new SpawnArrowMessage(),
                    MsgType.RemoveArrow => new RemoveArrowMessage(),
                    MsgType.Feedback => new FeedbackMessage(),
                    _ => null // type inconnu : on ignore
                };

                if (m == null) 
                    return null;   // type inconnu : on évite de lever une exception à chaque paquet piégé/inconnu
                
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
