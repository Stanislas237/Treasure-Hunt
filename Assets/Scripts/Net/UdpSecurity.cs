using System;
using System.Security.Cryptography;
using System.Threading;

namespace TreasureNet
{
    /// <summary>
    /// Clé secrète d'un joueur pour l'UDP, et compteurs anti-rejeu.
    /// Une session par joueur côté serveur, une seule côté client.
    /// </summary>
    public sealed class UdpSession
    {
        public const int KeySize = 32;

        public readonly byte[] Key;

        /// <summary>Dernier compteur reçu et accepté. Lu et écrit par le thread de RÉCEPTION uniquement.</summary>
        public long LastCounterIn;

        private long counterOut;

        public UdpSession(byte[] key) { Key = key; }

        /// <summary>Compteur du prochain datagramme envoyé : 1, 2, 3...</summary>
        public uint NextCounter() => (uint)Interlocked.Increment(ref counterOut);

        public static byte[] NewKey()
        {
            byte[] key = new byte[KeySize];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(key); // aléatoire cryptographique
            return key;
        }
    }

    /// <summary>
    /// Authentification des datagrammes UDP.
    ///
    /// Problème : en UDP, n'importe qui sur le réseau peut envoyer un datagramme au serveur en prétendant
    /// être le joueur 2 (usurpation), modifier un datagramme en route, ou rejouer un ancien datagramme capturé.
    ///
    /// Solution :
    ///   - à la connexion, le serveur envoie à chaque joueur une clé secrète de 32 octets PAR LE CANAL TLS
    ///   - chaque datagramme porte un compteur croissant et un MAC (code d'authentification) :
    ///         MAC = HMAC-SHA256(clé, direction + [id] + compteur + corps), tronqué à 8 octets
    ///   - le destinataire recalcule le MAC : s'il diffère, le datagramme est jeté (usurpé ou modifié)
    ///   - le destinataire refuse tout compteur inférieur ou égal au dernier reçu (rejeu, doublon)
    ///
    /// Formats :
    ///   client -> serveur : [id joueur : 1][compteur : 4][corps][MAC : 8]
    ///   serveur -> client :                 [compteur : 4][corps][MAC : 8]
    ///
    /// Le corps reste en CLAIR : les positions ne sont pas secrètes (tous les joueurs les voient).
    /// On garantit l'authenticité et l'intégrité, pas la confidentialité. Le chiffrement standard de
    /// l'UDP (DTLS) n'est pas disponible dans .NET. Surcoût : 13 octets par datagramme (à mesurer !).
    /// </summary>
    public static class UdpSecurity
    {
        public const int MacSize = 8;

        // La direction est incluse dans le MAC : un datagramme du client ne peut pas être
        // renvoyé tel quel au client en prétendant venir du serveur (attaque par réflexion).
        private const byte ClientToServer = 0x01;
        private const byte ServerToClient = 0x02;

        // ------------------------------------------------------------ Envoi

        public static byte[] SealFromClient(byte[] body, UdpSession session, byte playerId)
        {
            byte[] packet = new byte[1 + 4 + body.Length + MacSize];
            packet[0] = playerId;
            WriteUInt32(packet, 1, session.NextCounter());
            Buffer.BlockCopy(body, 0, packet, 5, body.Length);
            AppendMac(packet, 5 + body.Length, session.Key, ClientToServer);
            return packet;
        }

        public static byte[] SealFromServer(byte[] body, UdpSession session)
        {
            byte[] packet = new byte[4 + body.Length + MacSize];
            WriteUInt32(packet, 0, session.NextCounter());
            Buffer.BlockCopy(body, 0, packet, 4, body.Length);
            AppendMac(packet, 4 + body.Length, session.Key, ServerToClient);
            return packet;
        }

        // ------------------------------------------------------------ Réception

        /// <summary>
        /// Vérifie et décode un datagramme reçu par le SERVEUR. Retourne null s'il est rejeté
        /// (trop court, joueur inconnu, MAC faux, compteur déjà vu, contenu invalide).
        /// </summary>
        public static NetMessage OpenFromClient(byte[] data, int length, Func<byte, UdpSession> findSession, out byte playerId)
        {
            playerId = 0;
            if (length < 1 + 4 + 1 + MacSize) return null; // au minimum : id, compteur, 1 octet de type, MAC

            byte id = data[0];
            UdpSession session = findSession(id);
            if (session == null) return null;

            int macPos = length - MacSize;
            if (!MacIsValid(data, macPos, session.Key, ClientToServer)) return null;

            long counter = ReadUInt32(data, 1);
            if (counter <= session.LastCounterIn) return null; // rejeu, doublon ou datagramme en retard
            session.LastCounterIn = counter;

            byte[] body = new byte[macPos - 5];
            Buffer.BlockCopy(data, 5, body, 0, body.Length);
            NetMessage message = MessageCodec.Deserialize(body, body.Length);
            if (message != null) playerId = id;
            return message;
        }

        /// <summary>Même chose côté CLIENT, pour un datagramme venant du serveur.</summary>
        public static NetMessage OpenFromServer(byte[] data, int length, UdpSession session)
        {
            if (length < 4 + 1 + MacSize) return null;

            int macPos = length - MacSize;
            if (!MacIsValid(data, macPos, session.Key, ServerToClient)) return null;

            long counter = ReadUInt32(data, 0);
            if (counter <= session.LastCounterIn) return null;
            session.LastCounterIn = counter;

            byte[] body = new byte[macPos - 4];
            Buffer.BlockCopy(data, 4, body, 0, body.Length);
            return MessageCodec.Deserialize(body, body.Length);
        }

        // ------------------------------------------------------------ MAC

        /// <summary>Calcule le MAC de packet[0 .. macPos[ et l'écrit à la suite.</summary>
        private static void AppendMac(byte[] packet, int macPos, byte[] key, byte direction)
        {
            byte[] mac = ComputeMac(packet, macPos, key, direction);
            Buffer.BlockCopy(mac, 0, packet, macPos, MacSize);
        }

        private static bool MacIsValid(byte[] data, int macPos, byte[] key, byte direction)
        {
            byte[] expected = ComputeMac(data, macPos, key, direction);
            // Comparaison à temps constant : la durée ne révèle pas combien d'octets étaient corrects
            int diff = 0;
            for (int i = 0; i < MacSize; i++)
                diff |= expected[i] ^ data[macPos + i];
            return diff == 0;
        }

        private static byte[] ComputeMac(byte[] data, int count, byte[] key, byte direction)
        {
            byte[] input = new byte[1 + count];
            input[0] = direction;
            Buffer.BlockCopy(data, 0, input, 1, count);

            byte[] full;
            using (var hmac = new HMACSHA256(key))
                full = hmac.ComputeHash(input);

            byte[] mac = new byte[MacSize];
            Buffer.BlockCopy(full, 0, mac, 0, MacSize);
            return mac;
        }

        // ------------------------------------------------------------ Entiers en "network byte order"

        private static void WriteUInt32(byte[] buffer, int offset, uint value)
        {
            buffer[offset] = (byte)(value >> 24);
            buffer[offset + 1] = (byte)(value >> 16);
            buffer[offset + 2] = (byte)(value >> 8);
            buffer[offset + 3] = (byte)value;
        }

        private static uint ReadUInt32(byte[] buffer, int offset)
        {
            return ((uint)buffer[offset] << 24) | ((uint)buffer[offset + 1] << 16)
                 | ((uint)buffer[offset + 2] << 8) | buffer[offset + 3];
        }
    }
}
