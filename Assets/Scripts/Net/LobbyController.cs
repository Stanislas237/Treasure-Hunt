using System.Collections.Generic;
using TMPro;
using TreasureNet;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Remplace RoomPlayerManager (Mirror) dans la scène "Waiting".
/// Réutilise la même interface : un conteneur dont le premier enfant sert de modèle de ligne
///   enfant 0 : nom du joueur (TMP)
///   enfant 1 : texte "(ready)" / "(not ready)" (TMP)
///   enfant 2 : bouton (Image + Button) avec un TMP en enfant 0
///
/// Différence avec l'ancienne version : plus de sondage toutes les secondes.
/// L'affichage est reconstruit uniquement quand le serveur envoie un nouvel état (événement).
/// </summary>
public class LobbyController : MonoBehaviour
{
    [SerializeField] private Transform playerListContainer;
    [SerializeField] private TextMeshProUGUI countText;

    [Tooltip("Cocher à partir du jalon J3 : la scène de jeu utilise le nouveau réseau.")]
    [SerializeField] private bool loadGameSceneOnStart = false;

    [Tooltip("Nom exact de la scène de jeu dans les Build Settings.")]
    [SerializeField] private string gameSceneName = "Game";

    private readonly List<GameObject> rows = new();
    private GameClient client;
    private bool leaving;

    private void Start()
    {
        GameMaster.Instance.AddSoundOnButtons();
        playerListContainer.GetChild(0).gameObject.SetActive(false); // le modèle ne doit pas s'afficher

        NetCore core = NetCore.Instance;
        if (GameMaster.IsHost)
        {
            if (!core.StartHost(GameManager.PlayerName)) { LeaveToMenu(); return; }
        }
        else
        {
            core.StartClient(GameMaster.Address, NetCore.GamePort, GameManager.PlayerName);
        }

        client = core.Client;
        client.LobbyChanged += Refresh;
        client.GameStarted += OnGameStarted;
        client.Disconnected += LeaveToMenu;

        Refresh();
    }

    private void Update()
    {
        // Connexion impossible (serveur introuvable, refusée...) : retour au menu
        if (!leaving && client != null && client.Status == ClientStatus.Failed)
            LeaveToMenu();
    }

    private void OnDestroy()
    {
        if (client == null) return;
        client.LobbyChanged -= Refresh;
        client.GameStarted -= OnGameStarted;
        client.Disconnected -= LeaveToMenu;
    }

    /// <summary>Reconstruit la liste à partir du dernier état envoyé par le serveur.</summary>
    private void Refresh()
    {
        foreach (GameObject row in rows) Destroy(row);
        rows.Clear();

        GameObject template = playerListContainer.GetChild(0).gameObject;
        bool iAmHost = NetCore.Instance.IsHost;

        foreach (LobbyPlayer p in client.Lobby)
        {
            GameObject row = Instantiate(template, playerListContainer);
            row.SetActive(true);
            rows.Add(row);

            row.transform.GetChild(0).GetComponent<TextMeshProUGUI>().text = p.Name;
            row.transform.GetChild(1).GetComponent<TextMeshProUGUI>().text = p.Ready ? "(ready)" : "(not ready)";

            Transform buttonTransform = row.transform.GetChild(2);
            var label = buttonTransform.GetChild(0).GetComponent<TextMeshProUGUI>();
            var image = buttonTransform.GetComponent<Image>();
            var button = buttonTransform.GetComponent<Button>();
            button.onClick.RemoveAllListeners();

            if (p.Id == client.PlayerId)
            {
                // Ma ligne : bouton Ready / Cancel
                label.text = p.Ready ? "Cancel" : "Ready";
                image.color = p.Ready ? Color.yellow : Color.green;
                bool newState = !p.Ready;
                button.onClick.AddListener(() =>
                {
                    GameMaster.PlayClip2D("Click");
                    client.SetReady(newState); // le serveur décide, puis renvoie le nouvel état à tous
                });
            }
            else if (iAmHost)
            {
                // L'hôte peut exclure les autres
                label.text = "Disconnect";
                image.color = Color.red;
                byte targetId = p.Id;
                button.onClick.AddListener(() =>
                {
                    GameMaster.PlayClip2D("Click");
                    NetCore.Instance.Server?.Kick(targetId);
                });
            }
            else
            {
                label.text = "";
                image.color = Color.clear;
            }
        }

        countText.text = client.Lobby.Count + "/" + GameServer.MaxPlayers;
    }

    private void OnGameStarted()
    {
        if (loadGameSceneOnStart)
            Tools.LoadScene(name, gameSceneName);
        else
        {
            countText.text = "Partie lancée !";
            Debug.Log("[Lobby] StartGame reçu : la scène Game sera branchée au jalon J3/J4.");
        }
    }

    /// <summary>Bouton "retour" de l'interface (même nom que dans l'ancienne version).</summary>
    public void ToMenu() => LeaveToMenu();

    private void LeaveToMenu()
    {
        if (leaving) return;
        leaving = true;
        NetCore.Instance.Shutdown();
        Tools.LoadScene(name, "Menu");
    }
}
