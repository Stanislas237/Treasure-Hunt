using System;
using UnityEngine;
using TreasureNet;

/// <summary>
/// Point d'entrée réseau du jeu (remplace le NetworkManager de Mirror).
///
/// - Il survit aux changements de scène (DontDestroyOnLoad) : le serveur et le client
///   restent en vie entre le menu, le lobby et la partie.
/// - Il est créé automatiquement au premier accès à NetCore.Instance : rien à placer dans les scènes.
/// - C'est lui qui appelle Poll() à chaque frame : les messages reçus par les threads réseau
///   sont ainsi traités sur le thread principal de Unity.
/// </summary>
public class NetCore : MonoBehaviour
{
    /// <summary>Port de jeu (TCP et UDP).</summary>
    public const int GamePort = 7777;

    private static NetCore instance;
    private static bool quitting;

    public static NetCore Instance
    {
        get
        {
            if (instance == null && !quitting)
            {
                var go = new GameObject("NetCore");
                instance = go.AddComponent<NetCore>();
                DontDestroyOnLoad(go);
            }
            return instance;
        }
    }

    public GameServer Server { get; private set; }
    public GameClient Client { get; private set; }
    public LanDiscovery Discovery { get; private set; }

    /// <summary>Vrai si ce PC héberge la partie.</summary>
    public bool IsHost => Server != null && Server.IsRunning;

    /// <summary>Plafond de débit simulé sur l'UDP sortant du serveur, en octets/s (0 = illimité).</summary>
    public int SimBandwidthBps { get; private set; }

    private string hostName = "";
    private long nextAdvertiseTryMs;


    private void Awake()
    {
        if (instance != null && instance != this) { Destroy(gameObject); return; }
        instance = this;
        DontDestroyOnLoad(gameObject);

        NetLog.Log = Debug.Log;

        try
        {
            var cert = Resources.Load<TextAsset>("TreasureHuntServerCert");
            NetSecurity.Initialize(cert.bytes, "treasurehunt");
        }
        catch (Exception e) { Debug.LogError("[NetCore] certificat TLS non chargé : " + e.Message); }

        foreach (string arg in Environment.GetCommandLineArgs())
            if (arg == "-notls") 
                NetSecurity.UseTls = false;   // pour la démonstration Wireshark

        Discovery = new();        
        Application.runInBackground = true;
    }

    private void Update()
    {
        Server?.Poll();
        Client?.Poll();
        Discovery.Poll();
        UpdateAdvertising();
    }

    public void SetBandwidthLimit(int bytesPerSecond)
    {
        SimBandwidthBps = Mathf.Clamp(bytesPerSecond, 0, 1000000);
        Server?.SetBandwidthLimit(SimBandwidthBps);
    }

    /// <summary>
    /// L'hôte n'est annoncé sur le réseau que tant que le lobby est ouvert et pas plein.
    /// </summary>
    private void UpdateAdvertising()
    {
        bool shouldAdvertise = IsHost
                               && Server.Phase == ServerPhase.Lobby
                               && Server.PlayerCount < GameServer.MaxPlayers;

        if (shouldAdvertise && !Discovery.IsAdvertising)
        {
            if (NetClock.NowMs >= nextAdvertiseTryMs)
            {
                nextAdvertiseTryMs = NetClock.NowMs + 2000; // en cas d'échec, on réessaie dans 2 s
                Discovery.StartAdvertising(hostName, GamePort);
            }
        }
        else if (!shouldAdvertise && Discovery.IsAdvertising)
        {
            Discovery.Stop();
        }
    }

    /// <summary>Démarre le serveur ET se connecte à lui comme joueur (l'hôte est aussi un joueur).</summary>
    public bool StartHost(string playerName)
    {
        Shutdown();
        try
        {
            hostName = playerName;
            Server = new GameServer();
            Server.Start(GamePort);
            Client = new GameClient();
            Client.Connect("127.0.0.1", GamePort, playerName);
            return true;
        }
        catch (Exception e)
        {
            Debug.LogError("[NetCore] impossible de démarrer l'hôte : " + e.Message);
            Shutdown();
            return false;
        }
    }

    public void StartClient(string address, int port, string playerName)
    {
        Shutdown();
        Client = new GameClient();
        Client.Connect(address, port, playerName);
    }

    /// <summary>Valeurs courantes du simulateur de réseau (affichées par le HUD).</summary>
    public int SimLossPercent { get; private set; }
    public int SimDelayMs { get; private set; }

    /// <summary>
    /// Simule un mauvais réseau sur l'UDP de CE PC (client et serveur s'il est hôte).
    /// Le retard s'applique à chaque sens : le ping UDP augmente donc d'environ 2 x delayMs
    /// entre un client et l'hôte si les deux PC l'activent, ou de delayMs si un seul le fait.
    /// </summary>
    public void SetSimulation(int lossPercent, int delayMs)
    {
        SimLossPercent = Mathf.Clamp(lossPercent, 0, 90);
        SimDelayMs = Mathf.Clamp(delayMs, 0, 1000);
        Client?.SetSimulation(SimLossPercent, SimDelayMs);
        Server?.SetSimulation(SimLossPercent, SimDelayMs);
    }

    /// <summary>Coupe tout (serveur, client, découverte).</summary>
    public void Shutdown()
    {
        SimLossPercent = 0;
        SimDelayMs = 0;
        SimBandwidthBps = 0;
        Discovery?.Stop();
        Client?.Stop();
        Server?.Stop();
        Client = null;
        Server = null;
    }

    // IMPORTANT dans l'éditeur Unity : les threads et sockets survivent à la sortie du mode Play.
    // Sans cette fermeture, les ports restent occupés et le prochain Play échoue.
    private void OnApplicationQuit()
    {
        quitting = true;
        Shutdown();
    }

    private void OnDestroy()
    {
        if (instance == this)
        {
            Shutdown();
            instance = null;
        }
    }
}
