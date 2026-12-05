using System.Net;

namespace TreasureNet
{
    /// <summary>
    /// Sécurité du client : mise en place de l'authentification UDP à la réception du Welcome.
    /// La clé a voyagé par le canal TLS, donc un tiers qui écoute le réseau ne peut pas l'obtenir
    /// (sauf si TLS est désactivé avec -notls : démonstration de ce que TLS protège).
    /// </summary>
    public partial class GameClient
    {
        private UdpSession udpSession;

        /// <summary>Après cet appel, tout datagramme envoyé porte un MAC, et tout datagramme reçu est vérifié.</summary>
        private void SetupUdpSecurity(WelcomeMessage welcome)
        {
            UdpChannel channel = udp;
            if (channel == null || welcome.UdpKey == null || welcome.UdpKey.Length != UdpSession.KeySize)
            {
                NetLog.Log("[Client] clé UDP absente ou invalide : le canal UDP ne sera pas utilisable");
                return;
            }

            var session = new UdpSession(welcome.UdpKey);
            byte myId = welcome.PlayerId;

            channel.Encoder = (message, to) => UdpSecurity.SealFromClient(MessageCodec.Serialize(message), session, myId);
            channel.Decoder = (byte[] data, int length, IPEndPoint from, out byte playerId) =>
            {
                playerId = 0;
                return UdpSecurity.OpenFromServer(data, length, session);
            };
            udpSession = session;
        }
    }
}
