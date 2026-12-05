using TMPro;
using Mirror;
using UnityEngine;
using System.Linq;
using System.Collections;
using System.Collections.Generic;

public class GameManager : MonoBehaviour
{
    private static readonly WaitForSeconds _waitForSeconds0_5 = new(0.5f);
    private const int SpawnInterval = 15;
    [SerializeField]
    private TextMeshProUGUI timerText;
    [SerializeField]
    private Transform EndGamePanel;

    public float timeLeft = 181;
    public static GameObject CoinPrefab;
    public static GameObject TreasurePrefab;
    public List<Transform> SpawnedTreasures { get; private set; } = new();
    public List<Entity> Players { get; private set; } = new();

    public static string PlayerName { get; private set; } = string.Empty;

    public NetworkManager networkManager;
    public static GameManager Instance;

    protected virtual bool EndsLocally => true;      // à ajouter dans la classe

    protected virtual bool Awake()
    {
        if (GetType() != GameMaster.GameType)
        {
            Destroy(this);
            return false;
        }

        Instance = this;
        if (networkManager == null)
            networkManager = FindFirstObjectByType<NetworkManager>(FindObjectsInactive.Include);

        try { GameMaster.Instance.LaunchGame(); }
        catch { FindFirstObjectByType<GameMaster>().LaunchGame(); }

        GameMaster.Instance.AddSoundOnButtons();

        return true;
    }

    private void Start() => InvokeRepeating(nameof(InstantiateCoin), 3, SpawnInterval);

    private void Update()
    {
        if (timeLeft >= 0)
        {            
            timeLeft -= Time.deltaTime;
            if (timeLeft >= 0)
                timerText.text = $"{(int)timeLeft / 60}.{(int)timeLeft % 60:D2}";
            else if (EndsLocally)
                StartCoroutine(EndGame());
        }
    }

    protected virtual void InstantiateCoin()
    {
        var prefab = Random.Range(0, 10) > 7 ? TreasurePrefab : CoinPrefab;
        // Instantiate a coin or treasure at a random point in the oval area
        SpawnedTreasures.Add(Instantiate(prefab, GenerateRandomPointInOval(), prefab.transform.rotation).transform);
    }

    protected Vector3 GenerateRandomPointInOval(float radiusX = 9, float radiusY = 8.8f)
    {
        float angle = Random.Range(0f, Mathf.PI * 2); // Angle aléatoire entre 0° et 360°
        float r = Mathf.Sqrt(Random.Range(0f, 1f));   // Distance aléatoire (distribution uniforme)

        // Calcul des coordonnées
        Vector2 center = new(3.7f, 0); // Centre de l'ovale
        // Utilisation des rayons pour obtenir les coordonnées x et z
        float x = center.x + r * radiusX * Mathf.Cos(angle);
        float z = center.y + r * radiusY * Mathf.Sin(angle);

        return new Vector3(x, 0, z);
    }

    IEnumerator AnimateTextSizeCoroutine(TextMeshProUGUI textElement, string text, float targetSize, float duration)
    {
        float startSize = 300;
        float time = 0f;
        textElement.text = text;

        while (time < duration)
        {
            textElement.fontSize = Mathf.Lerp(startSize, targetSize, time / duration);
            time += Time.deltaTime;
            yield return null;
        }
        textElement.fontSize = targetSize;
        GameMaster.PlayClip2D(targetSize == 150 ? "LastText" : "Text");
    }

    protected IEnumerator EndGame()
    {
        CancelInvoke();
        EndGamePanel.parent.GetChild(0).gameObject.SetActive(false);
        GameMaster.PlayClip2D("End");

        // Récupérer le joueur local et le plus haut score
        int maxPoints = Players.Max(e => e.BonusPoints);
        int nbMaxPoints = Players.Count(e => e.BonusPoints == maxPoints);

        Player localPlayer = null;
        foreach (var e in Players)
            if (e is Player p) if (p.enabled)
                localPlayer = p;

        // Décider s'il gagne, perd, ou égalité
        Decision d;
        if (localPlayer?.BonusPoints >= maxPoints)
            if (nbMaxPoints == 1)
                d = Decision.Winner;
            else
                d = Decision.Draw;
        else
            d = Decision.Loser;


        foreach (var item in Players)
            item.enabled = false;

        EndGamePanel.gameObject.SetActive(true);
        yield return new WaitForSeconds(EndGamePanel.GetComponent<Animator>().GetCurrentAnimatorStateInfo(0).length);

        StartCoroutine(AnimateTextSizeCoroutine(EndGamePanel.GetChild(0).GetChild(0).GetComponent<TextMeshProUGUI>(), "The End", 100, 0.3f));
        yield return _waitForSeconds0_5;

        StartCoroutine(AnimateTextSizeCoroutine(EndGamePanel.GetChild(0).GetChild(1).GetComponent<TextMeshProUGUI>(), "Ranking", 50, 0.3f));
        yield return _waitForSeconds0_5;

        int i = 0;
        foreach (var e in Players.OrderByDescending(e => e.BonusPoints).ToList())
        {
            StartCoroutine(AnimateTextSizeCoroutine(EndGamePanel.GetChild(1).GetChild(i).GetChild(0).GetComponent<TextMeshProUGUI>(), e.GetName(), 36, 0.3f));
            StartCoroutine(AnimateTextSizeCoroutine(EndGamePanel.GetChild(1).GetChild(i).GetChild(1).GetComponent<TextMeshProUGUI>(), e.BonusPoints.ToString(), 60, 0.3f));
            yield return _waitForSeconds0_5;
            i++;
        }

        var LastTextElement = EndGamePanel.GetChild(2).GetComponent<TextMeshProUGUI>();
        StartCoroutine(AnimateTextSizeCoroutine(LastTextElement, d.ToString(), 150, 0.3f));
        LastTextElement.color = d switch
        {
            Decision.Winner => Color.green,
            Decision.Loser => Color.red,
            _ => Color.yellow
        };
    }

    public static void SetName(string newName) => PlayerName = newName;
}

enum Decision { Winner, Loser, Draw, }
