using System;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace TreasureNet
{
    /// <summary>
    /// Chiffrement du canal TCP avec TLS (SslStream).
    ///
    /// TLS apporte trois choses :
    ///   - CONFIDENTIALITÉ : un tiers qui écoute le réseau (Wireshark) ne lit que du bruit
    ///   - INTÉGRITÉ       : toute modification des octets en route est détectée
    ///   - AUTHENTICITÉ    : le client vérifie qu'il parle bien au bon serveur
    ///
    /// Pour l'authenticité, pas d'autorité de certification (un jeu universitaire n'en a pas) :
    /// on utilise un certificat auto-signé et le client l'ÉPINGLE ("certificate pinning") : il compare
    /// l'empreinte SHA-256 du certificat reçu à celle qu'il connaît déjà, et refuse tout autre certificat.
    ///
    /// LIMITE À CITER DANS LE RAPPORT : le certificat (avec sa clé privée) est fourni avec le jeu,
    /// donc un joueur qui l'extrait pourrait monter un faux serveur. Pour un vrai déploiement, chaque
    /// hôte générerait son propre certificat, ou on passerait par une autorité de certification.
    ///
    /// Cette classe ne dépend pas de Unity : NetCore lui fournit le fichier du certificat.
    /// </summary>
    public static class NetSecurity
    {
        /// <summary>Désactivable pour la démonstration (lancer le jeu avec l'argument -notls).</summary>
        public static bool UseTls = true;

        private const int HandshakeTimeoutMs = 10000; // une négociation RSA + TLS peut être lente quand la machine est très chargée
        private const string ServerName = "treasure-hunt"; // nom attendu (sans importance avec l'épinglage)

        private static X509Certificate2 serverCertificate;
        private static string pinnedFingerprint;

        public static bool IsInitialized => serverCertificate != null;

        /// <summary>Empreinte SHA-256 du certificat de référence (affichée par le HUD).</summary>
        public static string Fingerprint => pinnedFingerprint ?? "-";

        /// <summary>
        /// Charge le certificat (fichier PFX : certificat + clé privée). Appelé par NetCore au démarrage.
        /// </summary>
        public static void Initialize(byte[] pfxBytes, string password)
        {
            serverCertificate = new X509Certificate2(pfxBytes, password, X509KeyStorageFlags.Exportable);
            pinnedFingerprint = Sha256Hex(serverCertificate.RawData);
            NetLog.Log("[Sécurité] certificat chargé, empreinte SHA-256 : " + pinnedFingerprint);
        }

        /// <summary>
        /// Côté SERVEUR : lance la négociation TLS avec un client qui vient de se connecter.
        /// Bloquante, avec délai maximal : à exécuter dans un thread dédié.
        /// </summary>
        public static Stream WrapServer(TcpClient client)
        {
            client.ReceiveTimeout = HandshakeTimeoutMs;
            client.SendTimeout = HandshakeTimeoutMs;

            Stream stream = client.GetStream();
            if (!UseTls) return stream;

            if (serverCertificate == null)
                throw new InvalidOperationException("certificat TLS non chargé");

            var ssl = new SslStream(stream, false);
            ssl.AuthenticateAsServer(serverCertificate, false, SslProtocols.Tls12, false);

            client.ReceiveTimeout = 0; // négociation terminée : plus de délai pour la partie
            client.SendTimeout = 0;
            return ssl;
        }

        /// <summary>
        /// Côté CLIENT : négociation TLS, en n'acceptant QUE le certificat épinglé.
        /// </summary>
        public static Stream WrapClient(TcpClient client)
        {
            client.ReceiveTimeout = HandshakeTimeoutMs;
            client.SendTimeout = HandshakeTimeoutMs;

            Stream stream = client.GetStream();
            if (!UseTls) return stream;

            if (pinnedFingerprint == null)
                throw new InvalidOperationException("certificat TLS non chargé");

            var ssl = new SslStream(stream, false, ValidateServerCertificate);
            ssl.AuthenticateAsClient(ServerName, null, SslProtocols.Tls12, false);

            client.ReceiveTimeout = 0;
            client.SendTimeout = 0;
            return ssl;
        }

        /// <summary>
        /// Appelée pendant la négociation : le certificat reçu est-il EXACTEMENT celui qu'on attend ?
        /// (les erreurs de chaîne "auto-signé, autorité inconnue" sont normales et ignorées :
        /// c'est l'épinglage qui remplace la vérification par une autorité)
        /// </summary>
        private static bool ValidateServerCertificate(object sender, X509Certificate certificate,
                                                      X509Chain chain, SslPolicyErrors errors)
        {
            if (certificate == null) return false;
            string received = Sha256Hex(certificate.GetRawCertData());
            bool ok = string.Equals(received, pinnedFingerprint, StringComparison.OrdinalIgnoreCase);
            if (!ok) NetLog.Log("[Sécurité] certificat REFUSÉ, empreinte reçue : " + received);
            return ok;
        }

        private static string Sha256Hex(byte[] data)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "");
        }
    }
}
