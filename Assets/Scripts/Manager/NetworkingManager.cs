using System.Collections.Generic;
using TreasureNet;
using UnityEngine;

/// <summary>
/// Gestionnaire de la partie multijoueur (remplace la version Mirror).
/// Hérite toujours de GameManager : le reste du jeu (chrono, fin de partie, UI) ne change pas.
/// </summary>
public class NetworkingManager : GameManager
{
    [Tooltip("Le prefab joueur")]
    [SerializeField] private GameObject playerPrefab;

    [Tooltip("Optionnel : points d'apparition. Sinon, les joueurs sont placés en cercle autour du centre.")]
    [SerializeField] private Transform[] spawnPoints;

    private readonly Dictionary<byte, NetPlayerSync> syncs = new();
    private readonly Dictionary<ushort, SpawnableBonus> items = new();
    private GameClient client;
    private bool gameEnded;

    // En multijoueur, la fin de partie vient du serveur (message GameOver), pas du chrono local
    protected override bool EndsLocally => false;

    protected override bool Awake()
    {
        if (!base.Awake())
            return false;

        // Comme avant : on retire les personnages placés dans la scène pour le mode solo
        foreach (var entity in FindObjectsByType<Entity>(FindObjectsSortMode.None))
            Destroy(entity.gameObject);

        client = NetCore.Instance.Client;
        if (client == null || !client.InGame)
        {
            Debug.LogError("[NetworkingManager] Pas de partie en cours. Lancez le jeu depuis le Menu (Host / Join).");
            return true;
        }

        client.SnapshotReceived += OnSnapshot;
        client.LobbyChanged += OnLobbyChanged;
        client.CorrectionReceived += OnCorrection;
        client.Disconnected += LeaveToMenu;
        client.ItemSpawned += OnItemSpawned;
        client.ItemTaken += OnItemTaken;
        client.StatsReceived += OnStats;
        client.TimeSynced += OnTimeSynced;
        client.GameOver += OnGameOver;

        SpawnPlayers();
        gameObject.AddComponent<NetHud>(); // panneau de mesures (F3 pour l'afficher / le masquer)

        // Tout est en place et les abonnements sont faits : on peut recevoir les événements de jeu.
        // Le serveur attend ce message de chaque joueur avant de lancer le chrono.
        client.SendSceneReady();
        return true;
    }

    private void OnDestroy()
    {
        if (client == null) return;
        client.SnapshotReceived -= OnSnapshot;
        client.LobbyChanged -= OnLobbyChanged;
        client.CorrectionReceived -= OnCorrection;
        client.Disconnected -= LeaveToMenu;
        client.ItemSpawned -= OnItemSpawned;
        client.ItemTaken -= OnItemTaken;
        client.StatsReceived -= OnStats;
        client.TimeSynced -= OnTimeSynced;
        client.GameOver -= OnGameOver;
    }

    // Les pièces sont créées par le serveur (SpawnItemMessage). Sans cette redéfinition, la classe de base
    // en créerait localement, différentes sur chaque machine.
    protected override void InstantiateCoin() { }

    // ------------------------------------------------------------------ Création des joueurs

    private void SpawnPlayers()
    {
        foreach (LobbyPlayer lp in client.Lobby)
        {
            bool local = lp.Id == client.PlayerId;
            GetSpawn(lp.Id, out Vector3 pos, out Quaternion rot);

            GameObject go = Instantiate(playerPrefab, pos, rot);
            go.name = "Player " + lp.Name + (local ? " (local)" : "");

            go.GetComponent<NPlayer>().Initialize(lp.Id, lp.Name, local);

            var sync = go.AddComponent<NetPlayerSync>();
            sync.Initialize(client, go.GetComponent<NPlayer>(), local);
            syncs[lp.Id] = sync;
        }
    }

    private void GetSpawn(byte playerId, out Vector3 pos, out Quaternion rot)
    {
        int index = playerId - 1;
        if (spawnPoints != null && spawnPoints.Length > 0)
        {
            Transform t = spawnPoints[index % spawnPoints.Length];
            pos = t.position;
            rot = t.rotation;
            return;
        }
        // Repli : cercle de 3 m autour du centre de l'arène (3.7, 0), un joueur tous les 90 degrés
        float angle = index * Mathf.PI / 2f;
        pos = new Vector3(3.7f + 3f * Mathf.Cos(angle), 2f, 3f * Mathf.Sin(angle));
        rot = Quaternion.identity;
    }

    // ------------------------------------------------------------------ Événements réseau : joueurs

    private void OnSnapshot(SnapshotMessage snap)
    {
        foreach (PlayerSnapshot s in snap.Players)
            if (syncs.TryGetValue(s.Id, out NetPlayerSync sync))
                sync.OnSnapshot(s);
    }

    /// <summary>Le serveur renvoie la liste des joueurs quand quelqu'un part : on retire les absents.</summary>
    private void OnLobbyChanged()
    {
        var present = new HashSet<byte>();
        foreach (LobbyPlayer lp in client.Lobby) present.Add(lp.Id);

        var gone = new List<byte>();
        foreach (byte id in syncs.Keys)
            if (!present.Contains(id)) gone.Add(id);

        foreach (byte id in gone)
        {
            if (syncs[id] != null) Destroy(syncs[id].gameObject); // NPlayer.OnDestroy nettoie l'interface
            syncs.Remove(id);
        }
    }

    private void OnCorrection(float x, float y, float z)
    {
        if (syncs.TryGetValue(client.PlayerId, out NetPlayerSync local) && local != null)
            local.Teleport(new Vector3(x, y, z));
    }

    // ------------------------------------------------------------------ Événements réseau : règles du jeu (J4a)

    /// <summary>Le serveur annonce un nouvel objet : on le crée à l'identique chez tout le monde.</summary>
    private void OnItemSpawned(SpawnItemMessage m)
    {
        if (items.ContainsKey(m.ItemId)) return; // déjà connu (mise à jour d'un joueur en retard)

        GameObject prefab = m.Kind == ItemKind.Treasure ? TreasurePrefab : CoinPrefab;
        if (prefab == null) return;

        GameObject go = Instantiate(prefab, new Vector3(m.X, 0, m.Z), prefab.transform.rotation);
        if (!go.TryGetComponent(out SpawnableBonus bonus))
        {
            Destroy(go);
            return;
        }
        bonus.NetItemId = m.ItemId;
        items[m.ItemId] = bonus;
        SpawnedTreasures.Add(go.transform);
    }

    /// <summary>Le serveur a attribué l'objet : il disparaît chez tout le monde.</summary>
    private void OnItemTaken(ushort itemId, byte byPlayer)
    {
        if (!items.TryGetValue(itemId, out SpawnableBonus bonus)) return;
        items.Remove(itemId);
        if (bonus == null) return;

        if (byPlayer == client.PlayerId)
            GameMaster.PlayClip2D(bonus is Treasure ? "Treasure" : "Coin"); // le son n'est joué que pour celui qui ramasse
        Destroy(bonus.gameObject);
    }

    /// <summary>Points, arme et pièges de chaque joueur, tels que décidés par le serveur.</summary>
    private void OnStats(List<PlayerStats> stats)
    {
        foreach (PlayerStats s in stats)
            if (syncs.TryGetValue(s.Id, out NetPlayerSync sync) && sync != null && sync.TryGetComponent(out Entity entity))
                entity.ApplyServerStats(s.Points, WeaponName(s.Weapon), s.Mud, s.Spike);
    }

    private static string WeaponName(byte weapon)
    {
        return weapon switch
        {
            WeaponId.Sword => "Sword",
            WeaponId.Bow => "Bow",
            _ => "None",
        };
    }

    /// <summary>Le serveur corrige notre chronomètre local (il dérive légèrement avec le temps).</summary>
    private void OnTimeSynced(int timeLeftMs) => timeLeft = timeLeftMs / 1000f;

    private void OnGameOver()
    {
        if (gameEnded) return;
        gameEnded = true;
        StartCoroutine(EndGame()); // les scores finaux ont été reçus juste avant (TCP garde l'ordre)
    }

    private void LeaveToMenu()
    {
        NetCore.Instance.Shutdown();
        Tools.LoadScene(name, "Menu");
    }
}
