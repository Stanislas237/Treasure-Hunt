using System.Collections;
using System.Collections.Generic;
using TreasureNet;
using UnityEngine;

/// <summary>
/// Gestionnaire de la partie multijoueur (remplace la version Mirror).
/// Hérite toujours de GameManager : le reste du jeu (chrono, fin de partie, UI) ne change pas.
///
/// J3  : joueurs, positions (UDP + interpolation), corrections.
/// J4a : pièces, trésors, points, armes, chrono, fin de partie : décidés par le serveur.
/// J4b : coups, flèches et pièges : décidés par le serveur.
///
/// Ce script ne décide RIEN : il affiche ce que le serveur annonce, et envoie des demandes.
/// </summary>
public class NetworkingManager : GameManager
{
    [Tooltip("Le prefab joueur utilisé en multijoueur (l'ancien 'Game Player Prefab' du NetworkRoomManager), "
           + "sans NetworkIdentity ni NetworkTransform.")]
    [SerializeField] private GameObject playerPrefab;

    [Tooltip("Optionnel : points d'apparition. Sinon, les joueurs sont placés en cercle autour du centre.")]
    [SerializeField] private Transform[] spawnPoints;

    [Tooltip("Distance (mètres) à laquelle le joueur local demande à ramasser une pièce ou un trésor. "
           + "Le serveur vérifie de son côté (3 m max).")]
    [SerializeField] private float pickupRadius = 1.5f;

    private class WorldObject
    {
        public GameObject GameObject;
        public byte Kind;          // ItemKind
        public float NextRequest;  // pour ne pas redemander en boucle
    }

    private static readonly int TrapFadeOutHash = Animator.StringToHash("TrapFadeOut");

    private readonly Dictionary<byte, NetPlayerSync> syncs = new Dictionary<byte, NetPlayerSync>();
    private readonly Dictionary<ushort, WorldObject> items = new Dictionary<ushort, WorldObject>();
    private readonly Dictionary<ushort, GameObject> arrows = new Dictionary<ushort, GameObject>();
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
        client.Hit += OnHit;
        client.ArrowSpawned += OnArrowSpawned;
        client.ArrowRemoved += OnArrowRemoved;

        SpawnPlayers();
        gameObject.AddComponent<NetHud>(); // panneau de mesures (F3 pour l'afficher / le masquer)
        StartCoroutine(PickupLoop());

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
        client.Hit -= OnHit;
        client.ArrowSpawned -= OnArrowSpawned;
        client.ArrowRemoved -= OnArrowRemoved;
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
        pos = new Vector3(GameRules.ArenaCenterX + 3f * Mathf.Cos(angle), 2f, 3f * Mathf.Sin(angle));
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

    // ------------------------------------------------------------------ Objets du monde (pièces, trésors, pièges)

    /// <summary>Le serveur annonce un nouvel objet : on le crée à l'identique chez tout le monde.</summary>
    private void OnItemSpawned(SpawnItemMessage m)
    {
        if (items.ContainsKey(m.ItemId)) return; // déjà connu (mise à jour d'un joueur en retard)

        bool isBonus = m.Kind == ItemKind.Coin || m.Kind == ItemKind.Treasure;
        GameObject prefab;
        switch (m.Kind)
        {
            case ItemKind.Coin: prefab = CoinPrefab; break;
            case ItemKind.Treasure: prefab = TreasurePrefab; break;
            case ItemKind.Mud: prefab = Entity.MudPrefab; break;
            case ItemKind.Spike: prefab = Entity.SpikePrefab; break;
            default: return;
        }
        if (prefab == null) return;

        GameObject go;
        if (isBonus)
        {
            // Pièces et trésors : posés au sol (SpawnableBonus.Start trouve la hauteur par lancer de rayon)
            go = Instantiate(prefab, new Vector3(m.X, 0, m.Z), prefab.transform.rotation);
            if (!go.TryGetComponent(out SpawnableBonus bonus))
            {
                Destroy(go);
                return;
            }
            bonus.NetItemId = m.ItemId;
            SpawnedTreasures.Add(go.transform);
        }
        else
        {
            // Pièges : position exacte décidée par le serveur
            go = Instantiate(prefab, new Vector3(m.X, m.Y, m.Z), Quaternion.identity);
            go.AddComponent<NetWorldObject>().Id = m.ItemId;
        }

        items[m.ItemId] = new WorldObject { GameObject = go, Kind = m.Kind };
    }

    /// <summary>Le serveur a retiré l'objet (ramassé ou consommé) : il disparaît chez tout le monde.</summary>
    private void OnItemTaken(ushort itemId, byte byPlayer)
    {
        if (!items.TryGetValue(itemId, out WorldObject obj)) return;
        items.Remove(itemId);
        if (obj.GameObject == null) return;

        if (obj.Kind == ItemKind.Coin || obj.Kind == ItemKind.Treasure)
        {
            if (byPlayer == client.PlayerId) // le son n'est joué que pour celui qui ramasse
                GameMaster.PlayClip2D(obj.Kind == ItemKind.Treasure ? "Treasure" : "Coin");
            Destroy(obj.GameObject);
        }
        else
        {
            // Piège : on laisse jouer l'animation de disparition
            if (obj.GameObject.TryGetComponent(out Animator anim))
                anim.Play(TrapFadeOutHash);
            Destroy(obj.GameObject, 0.5f);
        }
    }

    /// <summary>
    /// Ramassage par PROXIMITÉ : 10 fois par seconde, on regarde si le joueur local est près d'une pièce
    /// ou d'un trésor, et on envoie une DEMANDE au serveur, qui vérifie la distance de son côté.
    /// Plus fiable que les colliders (qui dépendent du type de collider, de leur taille et de l'ordre
    /// d'exécution de la physique).
    /// </summary>
    private IEnumerator PickupLoop()
    {
        var wait = new WaitForSeconds(0.1f);
        while (true)
        {
            yield return wait;
            if (gameEnded || client == null) continue;
            if (!syncs.TryGetValue(client.PlayerId, out NetPlayerSync me) || me == null) continue;

            Vector3 myPos = me.transform.position;
            foreach (KeyValuePair<ushort, WorldObject> kv in items)
            {
                WorldObject obj = kv.Value;
                if (obj.GameObject == null || obj.Kind > ItemKind.Treasure) continue; // les pièges ne se ramassent pas
                if (Time.time < obj.NextRequest) continue;

                Vector3 delta = obj.GameObject.transform.position - myPos;
                delta.y = 0;
                if (delta.sqrMagnitude <= pickupRadius * pickupRadius)
                {
                    obj.NextRequest = Time.time + 0.5f; // si le serveur refuse, on réessaie dans 0,5 s
                    client.RequestPickup(kv.Key);
                }
            }
        }
    }

    // ------------------------------------------------------------------ Règles du jeu (J4a)

    /// <summary>Points, arme et pièges de chaque joueur, tels que décidés par le serveur.</summary>
    private void OnStats(List<PlayerStats> stats)
    {
        foreach (PlayerStats s in stats)
            if (syncs.TryGetValue(s.Id, out NetPlayerSync sync) && sync != null && sync.TryGetComponent(out Entity entity))
                entity.ApplyServerStats(s.Points, WeaponName(s.Weapon), s.Mud, s.Spike);
    }

    private static string WeaponName(byte weapon)
    {
        switch (weapon)
        {
            case WeaponId.Sword: return "Sword";
            case WeaponId.Bow: return "Bow";
            default: return "None";
        }
    }

    /// <summary>Le serveur corrige notre chronomètre local (il dérive légèrement avec le temps).</summary>
    private void OnTimeSynced(int timeLeftMs) => timeLeft = timeLeftMs / 1000f;

    private void OnGameOver()
    {
        if (gameEnded) return;
        gameEnded = true;
        StartCoroutine(EndGame()); // les scores finaux ont été reçus juste avant (TCP garde l'ordre)
    }

    // ------------------------------------------------------------------ Combat et flèches (J4b)

    /// <summary>
    /// Un joueur a été touché. Les POINTS arrivent par StatsMessage ; ici on ne gère que la réaction :
    /// le joueur touché (et lui seul) subit l'étourdissement et joue l'animation "Hit".
    /// Les autres écrans voient cette animation par la synchronisation habituelle, ce qui évite
    /// de la jouer deux fois (et de lancer des coroutines sur une copie distante).
    /// </summary>
    private void OnHit(byte attacker, byte target, byte damage)
    {
        if (target != client.PlayerId) return;
        if (syncs.TryGetValue(target, out NetPlayerSync sync) && sync != null && sync.TryGetComponent(out Entity entity))
            entity.TakeDamage(damage);
    }

    /// <summary>Une flèche part : on affiche son image, le serveur s'occupe de la simuler.</summary>
    private void OnArrowSpawned(SpawnArrowMessage m)
    {
        if (Entity.ArrowPrefab == null || arrows.ContainsKey(m.ArrowId)) return;

        var direction = new Vector3(m.Dx, m.Dy, m.Dz);
        if (direction.sqrMagnitude < 0.0001f) return;

        // Même orientation qu'en solo (Entity.FireArrow)
        Quaternion rotation = Quaternion.LookRotation(direction) * Quaternion.Euler(0, 90f, 0);
        GameObject go = Instantiate(Entity.ArrowPrefab, new Vector3(m.X, m.Y, m.Z), rotation);
        go.AddComponent<ArrowVisual>().Initialize(direction);
        arrows[m.ArrowId] = go;
    }

    private void OnArrowRemoved(ushort arrowId)
    {
        if (!arrows.TryGetValue(arrowId, out GameObject go)) return;
        arrows.Remove(arrowId);
        if (go != null) Destroy(go);
    }

    private void LeaveToMenu()
    {
        NetCore.Instance.Shutdown();
        Tools.LoadScene(name, "Menu");
    }
}
