using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace TreasureNet
{
    /// <summary>
    /// Une connexion TCP vers un correspondant.
    ///
    /// TCP est un FLUX d'octets : il ne garde pas les "frontières" des messages.
    /// Deux envois peuvent arriver collés, ou un seul coupé en deux.
    /// Solution : chaque message est précédé de sa taille (4 octets).
    ///
    ///   [taille : 4 octets][message : "taille" octets]
    ///
    /// Un thread dédié lit le flux (Read bloque) et dépose les messages dans Inbox.
    /// Unity (thread principal) vide Inbox dans Update().
    ///
    /// Le flux peut être le flux brut du socket, ou un SslStream (TLS) qui l'enveloppe :
    /// ce fichier n'a pas à savoir lequel, c'est NetSecurity qui choisit.
    /// </summary>
    public class TcpConnection
    {
        private const int MaxMessageSize = 64 * 1024; // protection : on refuse les tailles absurdes

        private readonly TcpClient client;
        private readonly Stream stream;
        private readonly Thread readThread;
        private readonly object sendLock = new();

        public readonly ConcurrentQueue<NetMessage> Inbox = new();
        public volatile bool Connected = true;

        // Compteurs pour mesurer la bande passante (octets applicatifs, hors en-têtes TLS/TCP/IP)
        public long BytesSent, BytesReceived, MessagesSent, MessagesReceived;

        public TcpConnection(TcpClient c) : this(c, c.GetStream()) { }

        public TcpConnection(TcpClient c, Stream s)
        {
            client = c;
            client.NoDelay = true; // désactive l'algorithme de Nagle : envoie tout de suite (moins de latence)
            stream = s;
            readThread = new Thread(ReadLoop) { IsBackground = true };
        }

        public void StartReading() => readThread.Start();

        public void Send(NetMessage m)
        {
            if (!Connected) return;

            byte[] payload = MessageCodec.Serialize(m);
            byte[] frame = new byte[4 + payload.Length];
            // "Network byte order" (big-endian) : l'ordre standard sur le réseau
            BitConverter.GetBytes(IPAddress.HostToNetworkOrder(payload.Length)).CopyTo(frame, 0);
            payload.CopyTo(frame, 4);

            try
            {
                lock (sendLock) // un seul thread écrit à la fois dans le flux
                    stream.Write(frame, 0, frame.Length);
                Interlocked.Add(ref BytesSent, frame.Length);
                Interlocked.Increment(ref MessagesSent);
            }
            catch { Disconnect(); }
        }

        private void ReadLoop()
        {
            try
            {
                byte[] header = new byte[4];
                while (Connected)
                {
                    if (!ReadExactly(header, 4)) break;
                    int len = IPAddress.NetworkToHostOrder(BitConverter.ToInt32(header, 0));
                    if (len <= 0 || len > MaxMessageSize) break; // taille invalide : on coupe

                    byte[] buf = new byte[len];
                    if (!ReadExactly(buf, len)) break;

                    Interlocked.Add(ref BytesReceived, 4 + len);
                    Interlocked.Increment(ref MessagesReceived);

                    NetMessage msg = MessageCodec.Deserialize(buf, len);
                    if (msg != null) Inbox.Enqueue(msg);
                }
            }
            catch { }
            Disconnect();
        }

        /// <summary>
        /// Lit EXACTEMENT "count" octets (Read peut en rendre moins : c'est le piège classique de TCP).
        /// </summary>
        private bool ReadExactly(byte[] buffer, int count)
        {
            int read = 0;
            while (read < count)
            {
                int n = stream.Read(buffer, read, count - read);
                if (n == 0) return false; // l'autre côté a fermé la connexion
                read += n;
            }
            return true;
        }

        public void Disconnect()
        {
            if (!Connected) return;
            Connected = false;
            try { client.Close(); } catch { }
        }
    }
}
