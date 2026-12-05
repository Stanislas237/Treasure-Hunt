using System;
using System.Net;

namespace TreasureNet
{
    /// <summary>
    /// Découverte de serveurs sur le réseau local (remplace Mirror.Discovery / CustomDiscovery).
    ///
    /// Principe :
    ///   - le CLIENT envoie un datagramme à l'adresse de diffusion 255.255.255.255:49999
    ///     (toutes les machines du réseau le reçoivent) : "y a-t-il un serveur ?"
    ///   - le SERVEUR écoute sur le port 49999 et répond directement au client
    ///     avec son nom et son port de jeu.
    ///
    /// C'est une belle démonstration d'UDP : un envoi vers plusieurs destinataires
    /// (broadcast), impossible avec TCP.
    ///
    /// Les réponses ne sont pas authentifiées : n'importe qui peut se faire passer pour un serveur
    /// de jeu sur le réseau local. Limite à citer dans le rapport (la sécurité du jeu lui-même
    /// repose sur le jeton et, plus tard, sur TLS).
    /// </summary>
    public class LanDiscovery
    {
        public const int DiscoveryPort = 49999;

        /// <summary>Appelé (dans Poll) quand un serveur répond : adresse IP, port de jeu, nom de l'hôte.</summary>
        public Action<string, int, string> ServerFound;

        private UdpChannel channel;
        private bool advertising, searching;
        private string hostName = "";
        private int tcpPort;
        private long lastRequestMs;

        public bool IsAdvertising => advertising;
        public bool IsSearching => searching;

        /// <summary>Côté serveur : répondre aux demandes des clients.</summary>
        public void StartAdvertising(string name, int gamePort)
        {
            Stop();
            hostName = name;
            tcpPort = gamePort;
            try
            {
                channel = new UdpChannel(DiscoveryPort);
                advertising = true;
                NetLog.Log("[Découverte] serveur annoncé sur le port UDP " + DiscoveryPort);
            }
            catch (Exception e)
            {
                channel = null;
                NetLog.Log("[Découverte] impossible d'écouter : " + e.Message);
            }
        }

        /// <summary>Côté client : chercher un serveur (une demande par seconde jusqu'à une réponse).</summary>
        public void StartSearching()
        {
            Stop();
            channel = new UdpChannel(0);
            channel.EnableBroadcast();
            searching = true;
            lastRequestMs = -10000; // pour envoyer la première demande tout de suite
        }

        /// <summary>À appeler à chaque frame (Update) sur le thread principal.</summary>
        public void Poll()
        {
            if (channel == null) return;

            while (channel.Inbox.TryDequeue(out UdpPacket packet))
            {
                if (advertising && packet.Message is DiscoveryRequestMessage)
                {
                    channel.Send(new DiscoveryResponseMessage { HostName = hostName, TcpPort = tcpPort }, packet.From);
                }
                else if (searching && packet.Message is DiscoveryResponseMessage response)
                {
                    Action<string, int, string> callback = ServerFound;
                    string address = packet.From.Address.ToString();
                    Stop(); // on prend le premier serveur trouvé
                    callback?.Invoke(address, response.TcpPort, response.HostName);
                    return;
                }
            }

            if (searching && NetClock.NowMs - lastRequestMs > 1000)
            {
                lastRequestMs = NetClock.NowMs;
                channel.Send(new DiscoveryRequestMessage(), new IPEndPoint(IPAddress.Broadcast, DiscoveryPort));
            }
        }

        public void Stop()
        {
            advertising = false;
            searching = false;
            channel?.Close();
            channel = null;
        }
    }
}
