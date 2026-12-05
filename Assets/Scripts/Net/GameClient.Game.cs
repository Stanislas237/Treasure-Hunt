using System;
using System.Collections.Generic;

namespace TreasureNet
{
    /// <summary>
    /// Événements de jeu reçus du serveur. Comme pour le lobby, ils sont déclenchés dans Poll(),
    /// donc sur le thread principal de Unity : on peut y créer ou détruire des objets sans risque.
    /// </summary>
    public partial class GameClient
    {
        public event Action<SpawnItemMessage> ItemSpawned;
        public event Action<ushort, byte> ItemTaken;          // (identifiant de l'objet, joueur qui l'a pris)
        public event Action<List<PlayerStats>> StatsReceived;
        public event Action<int> TimeSynced;                  // temps restant en millisecondes
        public event Action GameOver;

        /// <summary>"Ma scène de jeu est chargée, je suis prêt à recevoir les événements."</summary>
        public void SendSceneReady() => tcp?.Send(new SceneReadyMessage());

        /// <summary>"Je touche cet objet" : une DEMANDE, le serveur décide.</summary>
        public void RequestPickup(ushort itemId) => tcp?.Send(new PickupRequestMessage { ItemId = itemId });

        /// <summary>Appelé par Poll() pour les messages de jeu.</summary>
        private void HandleGameMessage(NetMessage msg)
        {
            switch (msg)
            {
                case SpawnItemMessage spawn:
                    ItemSpawned?.Invoke(spawn);
                    break;
                case ItemTakenMessage taken:
                    ItemTaken?.Invoke(taken.ItemId, taken.ByPlayer);
                    break;
                case StatsMessage stats:
                    StatsReceived?.Invoke(stats.Players);
                    break;
                case TimeSyncMessage time:
                    TimeSynced?.Invoke(time.TimeLeftMs);
                    break;
                case GameOverMessage _:
                    NetLog.Log("[Client] fin de partie");
                    GameOver?.Invoke();
                    break;
            }
        }
    }
}
