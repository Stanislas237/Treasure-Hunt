using TMPro;
using UnityEngine;
using TreasureNet;

/// <summary>
/// Correspondance nom d'animation <-> numéro. On envoie 1 octet sur le réseau au lieu d'une chaîne
/// de caractères ("Idle", "Run"...) : c'est de la bande passante économisée.
/// </summary>
public static class AnimIds
{
    public static readonly int[] hashes = { 
        Animator.StringToHash("Idle"), 
        Animator.StringToHash("Run"), 
        Animator.StringToHash("Walk"), 
        Animator.StringToHash("Hit"), 
        Animator.StringToHash("Jump"), 
        Animator.StringToHash("Slash"), 
        Animator.StringToHash("Shot"), 
        Animator.StringToHash("Punch") 
    };

    public const byte Unknown = 255;

    public static byte ToId(int hash)
    {
        for (int i = 0; i < hashes.Length; i++)
            if (hashes[i] == hash) 
                return (byte)i;
        return Unknown;
    }

    public static int ToHash(byte id) => id < hashes.Length ? hashes[id] : -1;
}

public class NPlayer : MonoBehaviour
{
    public bool IsLocalPlayer { get; private set; }

    public byte NetId { get; private set; }

    public string playerName = string.Empty;

    // J4 : deviendra une valeur décidée par le serveur
    public int BonusPoints;

    // Animation courante, lue par NetPlayerSync pour l'envoyer aux autres
    public byte CurrentAnimId { get; private set; }
    public byte AnimSeq { get; private set; }

    private static Transform TextDataParent;
    private Animator animator;
    private Entity entity;
    private PlayerUI playerUI;
    private Player player;
    private TextMeshProUGUI NameText;
    private byte lastRemoteAnimId = AnimIds.Unknown;
    private byte lastRemoteAnimSeq;
    private bool remoteAnimInit;

    /// <summary>Appelé par NetworkingManager juste après l'Instantiate (remplace OnStartClient).</summary>
    public void Initialize(byte id, string name, bool local)
    {
        NetId = id;
        playerName = name;
        IsLocalPlayer = local;
        tag = "Player";

        if (TextDataParent == null)
        {
            TextDataParent = FindFirstObjectByType<Canvas>().transform.GetChild(0);
            TextDataParent.GetChild(0).gameObject.SetActive(false);
        }

        TryGetComponent(out animator);
        TryGetComponent(out entity);
        TryGetComponent(out playerUI);
        TryGetComponent(out player);

        // Étiquette (nom + points) au-dessus du joueur
        var txtCtn = Instantiate(TextDataParent.GetChild(0), TextDataParent);
        txtCtn.gameObject.SetActive(true);
        NameText = txtCtn.GetChild(0).GetComponent<TextMeshProUGUI>();
        NameText.text = playerName;
        playerUI.Initialize((RectTransform)txtCtn);

        if (!IsLocalPlayer)
            Destroy(txtCtn.GetChild(2).gameObject);
    }

    private void OnDestroy()
    {
        if (playerUI != null && playerUI.rectTransform != null)
            Destroy(playerUI.rectTransform.gameObject);
        if (GameManager.Instance != null && player != null)
            GameManager.Instance.Players.Remove(player);
    }

    // ------------------------------------------------------------------
    // Animations
    // ------------------------------------------------------------------

    /// <summary>Appelé par Entity.PlayAnimation (joueur local) : mémorise l'animation à envoyer.</summary>
    public void CmdSetAnim(int hash)
    {
        CurrentAnimId = AnimIds.ToId(hash);
        unchecked { AnimSeq++; } // change à chaque appel : permet de rejouer deux fois la même animation
    }

    /// <summary>Appelé pour les joueurs distants : joue l'animation seulement si elle a changé.</summary>
    public void ApplyRemoteAnim(byte animId, byte animSeq)
    {
        if (remoteAnimInit && animId == lastRemoteAnimId && animSeq == lastRemoteAnimSeq)
            return;
        remoteAnimInit = true;
        lastRemoteAnimId = animId;
        lastRemoteAnimSeq = animSeq;

        int animHash = AnimIds.ToHash(animId);
        if (animHash != -1 && animator != null)
            animator.Play(animHash);
        if (animHash != -1 && entity != null)
            entity.PlayRemoteActionSounds(animId); // les sons ne viennent plus des événements d'animation
    }

    public void CmdSetWeapon(string _) { }

    public void CmdSetPoints(int value)
    {
        BonusPoints = value;
        if (playerUI != null) 
            playerUI.UpdatePoints(value);
    }

    public void SendSwordAttack() => NetCore.Instance.Client?.SendAttack(AttackKind.Sword);
    public void SendPunch() => NetCore.Instance.Client?.SendAttack(AttackKind.Punch);

    public void CmdSpawnArrow() => NetCore.Instance.Client?.SendFireArrow(); // le serveur calcule tout lui-même

    public void CmdSpawnObject(string name) => NetCore.Instance.Client?.SendThrowTrap(name == "Mud" ? TrapKind.Mud : TrapKind.Spike);

    public void CmdDestroyObject(GameObject obj, float timer)
    {
        if (obj == null) return;
        if (obj.TryGetComponent(out NetWorldObject w))
            NetCore.Instance.Client?.RequestPickup(w.Id); // piège consommé : on le demande au serveur
        else
            Destroy(obj, timer);
    }
}
