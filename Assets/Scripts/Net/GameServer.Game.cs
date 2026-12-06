using System;
using System.Collections.Generic;

namespace TreasureNet
{
    /// <summary>
    /// Règles du jeu, côté serveur. Le serveur est la SEULE source de vérité pour :
    ///   - le chronomètre et la fin de partie
    ///   - l'apparition des pièces et trésors
    ///   - le ramassage (le premier à le demander ET qui est assez proche l'obtient)
    ///   - les points, l'arme et les pièges de chaque joueur
    /// Les clients envoient des DEMANDES ("je touche l'objet 12") et reçoivent des RÉSULTATS.
    /// Aucun client ne peut s'attribuer des points : il n'existe pas de message pour cela.
    /// </summary>
    public partial class GameServer
    {
        // ---- Règles (valeurs reprises du mode solo) ----
        public const int GameDurationSec = GameRules.MatchDurationSec;
        private const int FirstSpawnDelayMs = (int)(GameRules.FirstSpawnDelaySec * 1000f);
        private const int SpawnIntervalMs = (int)(GameRules.SpawnIntervalSec * 1000f);
        private const int TimeSyncIntervalMs = 5000;
        private const int LoadTimeoutMs = 15000;     // on n'attend pas indéfiniment un joueur lent
        private const int CoinPoints = GameRules.CoinPoints;
        private const int TreasurePoints = GameRules.TreasurePoints;
        private const int FallPenalty = GameRules.FallPenalty;
        private const float PickupRange = 3f;        // distance max joueur-objet (mètres), avec marge de latence
        private const float ArenaCenterX = GameRules.ArenaCenterX;
        private const float ArenaRadiusX = GameRules.ArenaRadiusX;
        private const float ArenaRadiusZ = GameRules.ArenaRadiusZ;

        private class PlayerGameState
        {
            public int Points;
            public byte Weapon;
            public byte Mud = 1;
            public byte Spike = 1;
            public bool SceneReady;
            public long NextAttackMs;  // délai minimal entre deux attaques (J4b)
        }

        private class WorldItem
        {
            public ushort Id;
            public byte Kind;
            public float X, Y, Z;
        }

        private readonly Dictionary<byte, PlayerGameState> game = new();
        private readonly Dictionary<ushort, WorldItem> items = new();
        private readonly Random rand = new(); // thread principal uniquement
        private ushort nextItemId = 1;
        private bool gameLoading, gameRunning;
        private long loadDeadlineMs, gameEndMs, nextSpawnMs, nextTimeSyncMs;

        public bool IsGameRunning => gameRunning;

        // ------------------------------------------------------------ Points d'accroche

        /// <summary>Accroche 1 : la partie vient d'être lancée (appelé par CheckStart).</summary>
        private void OnGameStarting()
        {
            game.Clear();
            items.Clear();
            nextItemId = 1;
            foreach (RemotePlayer p in players.Values)
                if (p.Name != null) 
                    game[p.Id] = new();

            // "Barrière de chargement" : le jeu ne démarre que quand chaque client a chargé sa scène.
            // Sans elle, les premiers messages arriveraient pendant le chargement et seraient perdus.
            gameLoading = true;
            gameRunning = false;
            loadDeadlineMs = NetClock.NowMs + LoadTimeoutMs;
        }

        /// <summary>Accroche 2 : un message de jeu arrive en TCP (appelé par HandleTcp).</summary>
        private void HandleGameMessage(RemotePlayer p, NetMessage msg)
        {
            if (!game.TryGetValue(p.Id, out PlayerGameState state)) return; // joueur absent de cette partie

            switch (msg)
            {
                case SceneReadyMessage _:
                    state.SceneReady = true;
                    if (gameRunning) SendFullStateTo(p); // joueur en retard : on le met à jour
                    break;

                case PickupRequestMessage pick:
                    HandlePickup(p, state, pick.ItemId);
                    break;

                // J4b : combat, flèches, pièges (voir GameServer.Combat.cs)
                case AttackRequestMessage attack:
                    HandleAttack(p, state, attack.Kind);
                    break;
                case FireArrowRequestMessage _:
                    HandleFireArrow(p, state);
                    break;
                case ThrowTrapRequestMessage trap:
                    HandleThrowTrap(p, state, trap.Kind);
                    break;
            }
        }

        /// <summary>Accroche 3 : à chaque frame (appelé par Poll).</summary>
        private void UpdateGame()
        {
            long now = NetClock.NowMs;

            if (gameLoading)
            {
                if (AllScenesReady() || now >= loadDeadlineMs) BeginGame();
                return;
            }
            if (!gameRunning) return;

            if (now >= nextSpawnMs) { SpawnItem(); nextSpawnMs += SpawnIntervalMs; }
            if (now >= nextTimeSyncMs) { SendTimeSync(); nextTimeSyncMs = now + TimeSyncIntervalMs; }
            UpdateArrows(now);
            if (now >= gameEndMs) FinishGame();
        }

        /// <summary>Accroche 4 : un joueur vient de réapparaître après une chute (appelé par HandleState).</summary>
        private void OnPlayerRespawned(RemotePlayer p)
        {
            if (!gameRunning) return;
            if (game.TryGetValue(p.Id, out PlayerGameState state))
            {
                state.Points = Math.Max(0, state.Points - FallPenalty);
                BroadcastStats();
            }
        }

        // ------------------------------------------------------------ Déroulement

        private bool AllScenesReady()
        {
            foreach (RemotePlayer p in players.Values)
            {
                if (p.Name == null) continue;
                if (!game.TryGetValue(p.Id, out PlayerGameState s) || !s.SceneReady) return false;
            }
            return true;
        }

        private void BeginGame()
        {
            long now = NetClock.NowMs;
            gameLoading = false;
            gameRunning = true;
            gameEndMs = now + GameDurationSec * 1000L;
            nextSpawnMs = now + FirstSpawnDelayMs;
            nextTimeSyncMs = now + TimeSyncIntervalMs;
            SendTimeSync();
            BroadcastStats();
            NetLog.Log("[Serveur] la partie commence (" + GameDurationSec + " s)");
        }

        private void FinishGame()
        {
            gameRunning = false;
            BroadcastStats(); // scores finaux, TOUJOURS avant GameOver (TCP garde l'ordre)
            Broadcast(new GameOverMessage());
            NetLog.Log("[Serveur] fin de partie");
        }

        private void SendTimeSync()
        {
            int left = (int)Math.Max(0, gameEndMs - NetClock.NowMs);
            Broadcast(new TimeSyncMessage { TimeLeftMs = left });
        }

        private void SpawnItem()
        {
            // Point aléatoire uniforme dans l'ovale de l'arène (même formule que le mode solo)
            double angle = rand.NextDouble() * Math.PI * 2;
            double radius = Math.Sqrt(rand.NextDouble());
            var item = new WorldItem
            {
                Id = nextItemId++,
                Kind = GameRules.IsTreasureRoll(rand.Next(10)) ? ItemKind.Treasure : ItemKind.Coin, // 20 % de trésors
                X = ArenaCenterX + (float)(radius * ArenaRadiusX * Math.Cos(angle)),
                Z = (float)(radius * ArenaRadiusZ * Math.Sin(angle)),
            };
            items[item.Id] = item;
            Broadcast(new SpawnItemMessage { ItemId = item.Id, Kind = item.Kind, X = item.X, Z = item.Z });
        }

        /// <summary>
        /// Le serveur tranche. Une demande est acceptée seulement si :
        ///  - la partie est en cours et l'objet existe encore (le PREMIER message arrivé gagne)
        ///  - la position du joueur connue du serveur est proche de l'objet (anti-triche)
        /// </summary>
        private void HandlePickup(RemotePlayer p, PlayerGameState state, ushort itemId)
        {
            if (!gameRunning) return;
            if (!items.TryGetValue(itemId, out WorldItem item)) return; // déjà pris par quelqu'un d'autre

            // Piège consommé (le joueur en a subi l'effet) : il disparaît pour tout le monde.
            // Pas de contrôle de distance : l'effet "ralenti" peut éloigner le joueur du piège.
            if (item.Kind >= ItemKind.Mud)
            {
                items.Remove(itemId);
                Broadcast(new ItemTakenMessage { ItemId = itemId, ByPlayer = p.Id });
                return;
            }

            if (!p.HasState)
            {
                NetLog.Log("[Serveur] ramassage refusé : aucune position connue pour le joueur " + p.Id);
                return;
            }

            float dx = p.X - item.X, dz = p.Z - item.Z;
            if (dx * dx + dz * dz > PickupRange * PickupRange)
            {
                NetLog.Log("[Serveur] ramassage refusé : joueur " + p.Id + " à " + Math.Sqrt(dx * dx + dz * dz).ToString("F1") + " m de l'objet " + itemId);
                return; // trop loin : demande refusée
            }

            items.Remove(itemId);
            if (item.Kind == ItemKind.Coin)
                state.Points += CoinPoints;
            else
            {
                state.Points += TreasurePoints;
                GiveTreasureBonus(state);
            }

            Broadcast(new ItemTakenMessage { ItemId = itemId, ByPlayer = p.Id });
            BroadcastStats();
        }

        private void GiveTreasureBonus(PlayerGameState s)
        {
            switch (GameRules.RollChest(rand.NextDouble()))
            {
                case ChestReward.Sword: s.Weapon = WeaponId.Sword; break;
                case ChestReward.Bow: s.Weapon = WeaponId.Bow; break;
                case ChestReward.Spike: s.Spike++; break;
                case ChestReward.Mud: s.Mud++; break;
            }
        }

        // ------------------------------------------------------------ Diffusion

        private StatsMessage BuildStats()
        {
            var msg = new StatsMessage();
            foreach (KeyValuePair<byte, PlayerGameState> kv in game)
                if (players.TryGetValue(kv.Key, out RemotePlayer p) && p.Name != null) // ignore les joueurs partis
                    msg.Players.Add(new PlayerStats
                    {
                        Id = kv.Key, Points = kv.Value.Points, Weapon = kv.Value.Weapon,
                        Mud = kv.Value.Mud, Spike = kv.Value.Spike
                    });
            return msg;
        }

        private void BroadcastStats() => Broadcast(BuildStats());

        /// <summary>Remet un joueur en retard à jour : temps restant, objets présents, états.</summary>
        private void SendFullStateTo(RemotePlayer p)
        {
            p.Tcp.Send(new TimeSyncMessage { TimeLeftMs = (int)Math.Max(0, gameEndMs - NetClock.NowMs) });
            foreach (WorldItem item in items.Values)
                p.Tcp.Send(new SpawnItemMessage { ItemId = item.Id, Kind = item.Kind, X = item.X, Y = item.Y, Z = item.Z });
            p.Tcp.Send(BuildStats());
        }
    }
}
