using System.Collections.Generic;
using TreasureNet;
using UnityEngine;

/// <summary>
/// Gestionnaire de la partie multijoueur (remplace la version Mirror).
/// Hérite toujours de GameManager : le reste du jeu (chrono, fin de partie, UI) ne change pas.
///
/// Rôle au jalon J3 :
///  - créer un personnage par joueur du lobby (le nôtre est "local", les autres sont "distants")
///  - distribuer les snapshots reçus du serveur aux joueurs distants
///  - appliquer les corrections du serveur au joueur local
///  - retirer un joueur qui quitte la partie ; revenir au menu si la connexion est perdue
///
/// Les pièces et trésors n'apparaissent pas encore en multijoueur : le serveur s'en chargera au jalon J4.
/// </summary>
public class NetworkingManager : GameManager
{
    [Tooltip("Le prefab joueur utilisé en multijoueur (l'ancien 'Game Player Prefab' du NetworkRoomManager), "
           + "sans NetworkIdentity ni NetworkTransform.")]
    [SerializeField] private GameObject playerPrefab;

    [Tooltip("Optionnel : points d'apparition. Sinon, les joueurs sont placés en cercle autour du centre.")]
    [SerializeField] private Transform[] spawnPoints;

    private readonly Dictionary<byte, NetPlayerSync> syncs = new Dictionary<byte, NetPlayerSync>();
    private GameClient client;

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

        SpawnPlayers();
        gameObject.AddComponent<NetHud>(); // panneau de mesures (F3 pour l'afficher / le masquer)
        return true;
    }

    private void OnDestroy()
    {
        if (client == null) return;
        client.SnapshotReceived -= OnSnapshot;
        client.LobbyChanged -= OnLobbyChanged;
        client.CorrectionReceived -= OnCorrection;
        client.Disconnected -= LeaveToMenu;
    }

    // Les pièces seront créées par le serveur (J4). Sans cette redéfinition, la classe de base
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

    // ------------------------------------------------------------------ Événements réseau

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

    private void LeaveToMenu()
    {
        NetCore.Instance.Shutdown();
        Tools.LoadScene(name, "Menu");
    }
}
