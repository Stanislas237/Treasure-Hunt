using System;
using System.Diagnostics;

namespace TreasureNet
{
    /// <summary>
    /// Horloge haute précision (microsecondes) pour mesurer la latence.
    /// </summary>
    public static class NetClock
    {
        private static readonly Stopwatch sw = Stopwatch.StartNew();
        public static long NowUs => (long)(sw.ElapsedTicks * (1000000.0 / Stopwatch.Frequency));
        public static long NowMs => sw.ElapsedMilliseconds;
    }

    /// <summary>
    /// Le code réseau reste indépendant de Unity : NetTest branche Debug.Log ici.
    /// </summary>
    public static class NetLog
    {
        public static Action<string> Log = _ => { };
    }

    /// <summary>
    /// Paramètres réseau réglables en cours de partie (HUD de test).
    /// Ce sont exactement les "boutons" à tourner pendant la démo et les mesures :
    /// on observe leur effet sur la latence, la bande passante et la fluidité.
    /// </summary>
    public static class NetConfig
    {
        /// <summary>Fréquence d'envoi de la position du joueur local vers le serveur (par seconde).</summary>
        public static int ClientSendRateHz = 20;

        /// <summary>Fréquence d'envoi des snapshots du serveur vers les clients (par seconde).</summary>
        public static int ServerSnapshotRateHz = 20;

        /// <summary>Retard volontaire d'affichage des autres joueurs (secondes) : absorbe la gigue du réseau.</summary>
        public static float InterpolationDelaySec = 0.1f;
    }
}
