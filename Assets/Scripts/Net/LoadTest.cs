using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using TreasureNet;
using UnityEngine;

/// <summary>
/// Test de charge : montre comment la bande passante du serveur évolue avec le nombre de joueurs,
/// et comment le contrôle de congestion la contient.
///
/// Utilisation : une scène vide "LoadTest" avec un GameObject portant ce script.
/// Pour chaque nombre de joueurs de la liste, le test :
///   1. démarre un serveur (ce PC) et y connecte N-1 bots, plus le joueur hôte
///   2. lance la partie, laisse le réseau se stabiliser 5 s, puis mesure pendant 10 s
///   3. note le débit UDP du serveur et la cadence de snapshots de chaque joueur
/// Les résultats s'affichent et sont enregistrés dans un fichier CSV (pour Excel).
/// </summary>
public class LoadTest : MonoBehaviour
{
    private static readonly WaitForSeconds _waitForSeconds0_2 = new(0.2f);
    private static readonly WaitForSeconds _waitForSeconds0_5 = new(0.5f);
    private static readonly WaitForSeconds _waitForSeconds1_5 = new(1.5f);
    private static readonly WaitForSeconds _waitForSeconds5 = new(5f);
    private static readonly WaitForSeconds _waitForSeconds10 = new(10f);

    private struct Row
    {
        public int Requested, Players;
        public float UpBps, DownBps, BytesPerDatagram;
        public string Rates;
    }

    private string playerCounts = "2,4,8,16,32";
    private string capKilobytes = "0";   // plafond de débit du serveur en ko/s (0 = illimité)
    private string status = "Prêt.";
    private string csvPath = "";
    private bool running;

    private readonly List<BotClient> bots = new();
    private readonly List<Row> rows = new();

    private void Update()
    {
        foreach (BotClient bot in bots) bot.Tick(Time.deltaTime);
    }

    private void OnGUI()
    {
        GUI.matrix = Matrix4x4.Scale(Vector3.one * 1.4f);
        GUILayout.BeginArea(new Rect(10, 10, 620, 700));

        GUILayout.Label("TEST DE CHARGE");
        GUI.enabled = !running;
        GUILayout.Label("Nombres de joueurs à tester (séparés par des virgules)");
        playerCounts = GUILayout.TextField(playerCounts);
        GUILayout.Label("Plafond de débit du serveur, en ko/s (0 = illimité ; essayez 10 pour voir la congestion)");
        capKilobytes = GUILayout.TextField(capKilobytes);
        if (GUILayout.Button("Lancer le test")) StartCoroutine(RunAll());
        GUI.enabled = true;
        if (running && GUILayout.Button("Arrêter")) { StopAllCoroutines(); Teardown(); running = false; status = "Arrêté."; }

        GUILayout.Space(8);
        GUILayout.Label(status);
        if (csvPath != "") GUILayout.Label("CSV : " + csvPath);

        GUILayout.Space(8);
        GUILayout.Label("Joueurs (connectés/demandés) | Envoi serveur | Réception serveur | Octets/datagramme | Cadences");
        foreach (Row r in rows)
            GUILayout.Label(r.Players + "/" + r.Requested + " | " + (r.UpBps / 1000f).ToString("F1") + " ko/s | " + (r.DownBps / 1000f).ToString("F1")
                            + " ko/s | " + r.BytesPerDatagram.ToString("F0") + " | " + r.Rates);
        GUILayout.EndArea();
    }

    private IEnumerator RunAll()
    {
        running = true;
        rows.Clear();
        csvPath = "";

        var counts = new List<int>();
        foreach (string part in playerCounts.Split(','))
            if (int.TryParse(part.Trim(), out int n) && n >= 2 && n <= 64) counts.Add(n);

        int.TryParse(capKilobytes, out int capKb);

        foreach (int n in counts)
            yield return RunStep(n, capKb * 1000);

        GameServer.MaxPlayers = 4;
        csvPath = WriteCsv();
        status = "Terminé.";
        running = false;
    }

    private IEnumerator RunStep(int players, int capBytesPerSecond)
    {
        NetCore core = NetCore.Instance;
        core.Shutdown();
        yield return _waitForSeconds0_5;

        status = players + " joueurs : démarrage du serveur...";
        GameServer.MaxPlayers = Mathf.Max(4, players);
        if (!core.StartHost("Hote")) { status = "Échec du démarrage du serveur."; yield break; }

        // Les bots se connectent UN PAR UN : on attend que le bot soit connecté avant de lancer le suivant.
        // (La négociation TLS coûte un calcul RSA côté serveur : 31 négociations simultanées dans un seul
        // processus saturent la machine et dépassent le délai autorisé.) Trois tentatives par bot.
        int failures = 0;
        for (int i = 1; i < players; i++)
        {
            BotClient bot = null;
            for (int attempt = 1; attempt <= 3 && (bot == null || !bot.IsConnected); attempt++)
            {
                if (bot != null) { bot.Stop(); bots.Remove(bot); }
                bot = new BotClient(i, "127.0.0.1", NetCore.GamePort);
                bots.Add(bot);
                status = players + " joueurs : connexion du bot " + i + "/" + (players - 1) + " (essai " + attempt + ")";

                float limit = Time.time + 12f;
                while (Time.time < limit && !bot.IsConnected && bot.Client.Status != ClientStatus.Failed)
                    yield return null;
            }
            if (!bot.IsConnected) { failures++; bot.Stop(); bots.Remove(bot); }
        }
        if (failures > 0) Debug.LogWarning("[LoadTest] " + failures + " bot(s) n'ont pas pu se connecter après 3 essais");

        // On attend que tout le monde soit connecté AVANT de se déclarer prêt :
        // sinon la partie démarrerait dès que les deux premiers sont prêts.
        float deadline = Time.time + 15f;
        while (Time.time < deadline && !AllConnected(core)) yield return null;

        foreach (BotClient bot in bots) bot.SetReady();
        core.Client.SetReady(true);

        status = players + " joueurs : attente du début de partie...";
        deadline = Time.time + 15f;
        while (Time.time < deadline && !core.Client.InGame) yield return null;
        if (!core.Client.InGame) { status = "La partie n'a pas démarré (" + players + " joueurs)."; Teardown(); yield break; }
        core.Client.SendSceneReady();

        core.SetBandwidthLimit(capBytesPerSecond); // plafond appliqué une fois la partie lancée

        status = players + " joueurs : stabilisation (5 s)...";
        yield return _waitForSeconds5;

        long sent0 = core.Server.UdpBytesSent, recv0 = core.Server.UdpBytesReceived, packets0 = core.Server.UdpPacketsSent;
        float t0 = Time.realtimeSinceStartup;
        status = players + " joueurs : mesure (10 s)...";
        yield return _waitForSeconds10;

        float dt = Time.realtimeSinceStartup - t0;
        long packets = core.Server.UdpPacketsSent - packets0;
        long sent = core.Server.UdpBytesSent - sent0;
        rows.Add(new Row
        {
            Requested = players,
            Players = core.Server.PlayerCount,
            UpBps = sent / dt,
            DownBps = (core.Server.UdpBytesReceived - recv0) / dt,
            BytesPerDatagram = packets > 0 ? (float)sent / packets : 0f,
            Rates = core.Server.CongestionSummary(),
        });

        Teardown();
        yield return _waitForSeconds1_5;
    }

    private bool AllConnected(NetCore core)
    {
        if (core.Client == null || core.Client.Status != ClientStatus.Connected) return false;
        foreach (BotClient bot in bots) if (!bot.IsConnected) return false;
        return true;
    }

    private void Teardown()
    {
        foreach (BotClient bot in bots) bot.Stop();
        bots.Clear();
        NetCore.Instance.Shutdown();
        GameServer.MaxPlayers = 4;
    }

    private string WriteCsv()
    {
        string path = Path.Combine(Application.persistentDataPath, "loadtest_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".csv");
        CultureInfo fr = CultureInfo.GetCultureInfo("fr-FR");
        var sb = new StringBuilder();
        sb.AppendLine("joueurs_demandes;joueurs_connectes;envoi_serveur_o_s;reception_serveur_o_s;octets_par_datagramme;envoi_par_joueur_o_s;cadences");
        foreach (Row r in rows)
            sb.AppendLine(string.Join(";", r.Requested, r.Players, r.UpBps.ToString("F0", fr), r.DownBps.ToString("F0", fr),
                r.BytesPerDatagram.ToString("F0", fr), (r.UpBps / r.Players).ToString("F0", fr), r.Rates));
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        return path;
    }

    private void OnDestroy()
    {
        foreach (BotClient bot in bots) bot.Stop();
    }
}
