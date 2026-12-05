using TMPro;
using UnityEngine;
using System.Collections;
using UnityEngine.SceneManagement;

public class Menu : MonoBehaviour
{
    private static readonly int EnterNameHash = Animator.StringToHash("EnterName");
    private static readonly WaitForSeconds _waitForSeconds0_3 = new(0.3f);
    private static readonly int SearchingHash = Animator.StringToHash("Searching");
    private bool isSearchingServer = false;

    [SerializeField]
    Animator PanelAnimator;

    [SerializeField]
    TMP_InputField inputField;

    void Start()
    {
        GameMaster.Instance.AddSoundOnButtons();
        GameManager.SetName(PlayerPrefs.GetString("PlayerName", string.Empty));
        inputField.text = GameManager.PlayerName;
        inputField.onValueChanged.AddListener(newText =>
        {
            GameManager.SetName(newText);
            PlayerPrefs.SetString("PlayerName", newText);
            PlayerPrefs.Save();
        });
    }

    public void OnClickHost()
    {
        if (isSearchingServer || IncorrectName())
            return;

        isSearchingServer = true;
        StartCoroutine(Host());
    }

    IEnumerator Host()
    {
        yield return _waitForSeconds0_3;

        GameMaster.GameType = typeof(NetworkingManager);
        GameMaster.IsHost = true;
        Tools.LoadScene(name, "Waiting");        
    }

    public void OnClickJoin()
    {
        if (isSearchingServer || IncorrectName())
            return;

        isSearchingServer = true;
        StartCoroutine(Join());
    }

    IEnumerator Join()
    {
        PanelAnimator.Play(SearchingHash);
        var discovery = NetCore.Instance.Discovery;
        discovery.ServerFound = (address, port, hostName) =>
        {
            GameMaster.IsHost = false;
            GameMaster.Address = address;
            Tools.LoadScene(name, "Waiting");
        };

        GameMaster.GameType = typeof(NetworkingManager);
        discovery.StartSearching();

        yield return null;
        yield return new WaitForSeconds(PanelAnimator.GetCurrentAnimatorStateInfo(0).length);

        discovery.Stop();
        isSearchingServer = false;
    }

    public void OnClickPlay()
    {
        if (isSearchingServer || IncorrectName())
            return;

        isSearchingServer = true;
        StartCoroutine(Play());
    }

    IEnumerator Play()
    {
        yield return _waitForSeconds0_3;

        GameMaster.GameType = typeof(GameManager);
        Tools.LoadScene(name, "Game");
    }

    private bool IncorrectName()
    {
        if (string.IsNullOrEmpty(GameManager.PlayerName))
        {
            PanelAnimator.Play(EnterNameHash);
            GameMaster.PlayClip2D("Error");
        }
        return string.IsNullOrEmpty(GameManager.PlayerName);
    }
}


public static class Tools
{
    public static void LoadScene(string _, string name)
    {
        SceneManager.LoadScene(name);
    }
}
