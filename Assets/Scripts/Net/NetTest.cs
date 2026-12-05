using UnityEngine;
using TreasureNet;

/// <summary>
/// Script de test du jalon J1. À mettre sur un GameObject vide dans une scène vide.
/// Un ordinateur clique sur "Héberger", les autres entrent son adresse IP et cliquent sur "Rejoindre".
/// </summary>
public class NetTest : MonoBehaviour
{
    private string ip = "127.0.0.1";
    private string port = "7777";
    private string playerName = "Joueur";
    private string error = "";

    private GameServer server;
    private GameClient client;

    private void Awake()
    {
        NetLog.Log = Debug.Log;
        // Indispensable : sans cela, le jeu s'arrête de traiter le réseau quand la fenêtre perd le focus
        // (cas de deux instances lancées sur le même PC).
        Application.runInBackground = true;
    }

    private void Update()
    {
        server?.Poll();
        client?.Poll();
    }

    private void OnGUI()
    {
        GUI.matrix = Matrix4x4.Scale(Vector3.one * 1.5f);
        GUILayout.BeginArea(new Rect(10, 10, 420, 600));

        if (client == null)
        {
            GUILayout.Label("Nom");
            playerName = GUILayout.TextField(playerName, 16);
            GUILayout.Label("Adresse IP du serveur (pour Rejoindre)");
            ip = GUILayout.TextField(ip);
            GUILayout.Label("Port");
            port = GUILayout.TextField(port);

            if (GUILayout.Button("Héberger (serveur + client)")) StartHost();
            if (GUILayout.Button("Rejoindre")) StartClient();
            if (error != "") GUILayout.Label("Erreur : " + error);
        }
        else
        {
            GUILayout.Label("État : " + client.Status + "   (id " + client.PlayerId + ")");
            GUILayout.Label("UDP prêt : " + client.UdpReady);
            GUILayout.Label("Ping TCP : " + FormatPing(client.TcpPingMs));
            GUILayout.Label("Ping UDP : " + FormatPing(client.UdpPingMs));
            GUILayout.Label("TCP  envoyé/reçu : " + client.TcpBytesSent + " / " + client.TcpBytesReceived + " octets");
            GUILayout.Label("UDP  envoyé/reçu : " + client.UdpBytesSent + " / " + client.UdpBytesReceived + " octets");

            if (server != null && server.IsRunning)
            {
                GUILayout.Space(10);
                GUILayout.Label("--- Joueurs connectés (vue serveur) ---");
                foreach (string line in server.Describe()) GUILayout.Label(line);
            }

            GUILayout.Space(10);
            if (GUILayout.Button("Arrêter")) StopAll();
        }

        GUILayout.EndArea();
    }

    private static string FormatPing(double ms) => ms < 0 ? "-" : ms.ToString("F1") + " ms";

    private void StartHost()
    {
        error = "";
        try
        {
            int p = int.Parse(port);
            server = new GameServer();
            server.Start(p);
            client = new GameClient();
            client.Connect("127.0.0.1", p, playerName);
        }
        catch (System.Exception e)
        {
            error = e.Message;
            StopAll();
        }
    }

    private void StartClient()
    {
        error = "";
        try
        {
            client = new GameClient();
            client.Connect(ip, int.Parse(port), playerName);
        }
        catch (System.Exception e)
        {
            error = e.Message;
            StopAll();
        }
    }

    private void StopAll()
    {
        client?.Stop();
        server?.Stop();
        client = null;
        server = null;
    }

    // IMPORTANT dans l'éditeur Unity : les threads et sockets survivent à la sortie du mode Play.
    // Sans cette fermeture, le port reste occupé et le prochain Play échoue.
    private void OnDestroy() => StopAll();
    private void OnApplicationQuit() => StopAll();
}
