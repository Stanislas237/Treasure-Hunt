using TreasureNet;
using UnityEngine;

/// <summary>
/// Joueur simulé, pour les tests de charge : il se connecte comme un vrai client (TLS, UDP authentifié,
/// retours de congestion...), puis se promène au hasard dans l'arène en envoyant sa position.
/// Il n'a ni écran ni physique : c'est le moyen d'avoir 8, 16 ou 32 joueurs avec un seul PC.
/// </summary>
public class BotClient
{
    private const float Speed = 3f;                    // inférieur à la vitesse max autorisée (4 m/s)
    private const float ArenaRadius = 8f;

    public readonly GameClient Client = new();

    private bool readySent, sceneReadySent;
    private float x, z, dirX, dirZ, nextTurnTime, sendTimer;

    public BotClient(int number, string host, int port)
    {
        x = GameRules.ArenaCenterX + Random.Range(-5f, 5f);
        z = GameRules.ArenaCenterZ + Random.Range(-5f, 5f);
        PickDirection();
        Client.Connect(host, port, "Bot" + number);
    }

    public bool IsConnected => Client.Status == ClientStatus.Connected;

    /// <summary>Se déclare prêt (appelé quand TOUS les bots sont connectés, sinon la partie démarre trop tôt).</summary>
    public void SetReady()
    {
        if (readySent) return;
        readySent = true;
        Client.SetReady(true);
    }

    public void Tick(float dt)
    {
        Client.Poll();
        if (!Client.InGame) return;

        if (!sceneReadySent)
        {
            sceneReadySent = true;
            Client.SendSceneReady(); // "ma scène est chargée" : le serveur attend ce message de chaque joueur
        }

        // Marche aléatoire : on change de direction toutes les 1 à 2,5 s, et on revient vers le centre au bord de l'arène
        if (Time.time >= nextTurnTime) PickDirection();
        x += dirX * Speed * dt;
        z += dirZ * Speed * dt;
        float dx = x - GameRules.ArenaCenterX;
        if (dx * dx + z * z > ArenaRadius * ArenaRadius)
        {
            dirX = -dx; dirZ = -z;
            float len = Mathf.Sqrt(dirX * dirX + dirZ * dirZ);
            dirX /= len; dirZ /= len;
        }

        sendTimer += dt;
        float interval = 1f / Mathf.Max(1, NetConfig.ClientSendRateHz);
        if (sendTimer >= interval)
        {
            sendTimer -= interval;
            float yaw = Mathf.Atan2(dirX, dirZ) * Mathf.Rad2Deg;
            Client.SendPlayerState(x, 0.1f, z, yaw, 0, 0, 0);
        }
    }

    private void PickDirection()
    {
        float angle = Random.value * Mathf.PI * 2f;
        dirX = Mathf.Cos(angle);
        dirZ = Mathf.Sin(angle);
        nextTurnTime = Time.time + Random.Range(1f, 2.5f);
    }

    public void Stop() => Client.Stop();
}
