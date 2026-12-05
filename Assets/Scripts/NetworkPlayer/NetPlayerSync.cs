using System.Collections.Generic;
using TreasureNet;
using UnityEngine;

/// <summary>
/// Tampon des derniers snapshots reçus pour UN joueur distant, avec lecture interpolée.
///
/// Pourquoi interpoler ? Les positions arrivent 20 fois par seconde, avec une cadence irrégulière
/// (gigue) et parfois des trous (paquets perdus). Si on affichait chaque position dès son arrivée,
/// le personnage "sauterait" d'un point à l'autre. À la place, on affiche le joueur légèrement
/// DANS LE PASSÉ (InterpolationDelaySec) : on a toujours un snapshot avant et un après l'instant
/// affiché, et on glisse de l'un à l'autre.
/// Compromis : plus le retard est grand, plus c'est fluide, mais plus l'image des autres est ancienne.
/// </summary>
public class SnapshotBuffer
{
    private struct Entry
    {
        public double T;
        public Vector3 Pos;
        public float Yaw;
        public byte AnimId, AnimSeq;
    }

    private const float TeleportDistance = 6f; // au-delà : téléportation (respawn), pas d'interpolation
    private const int MaxEntries = 32;
    private readonly List<Entry> entries = new();

    public int Count => entries.Count;

    public void Add(double time, Vector3 pos, float yaw, byte animId, byte animSeq)
    {
        if (entries.Count > 0)
        {
            Entry last = entries[^1];
            if (time <= last.T) return;
            if ((pos - last.Pos).magnitude > TeleportDistance)
                entries.Clear(); // on repart de zéro : pas de glissement à travers la carte
        }
        entries.Add(new Entry { T = time, Pos = pos, Yaw = yaw, AnimId = animId, AnimSeq = animSeq });
        if (entries.Count > MaxEntries) entries.RemoveAt(0);
    }

    /// <summary>Position, rotation et animation du joueur à l'instant "renderTime".</summary>
    public bool Sample(double renderTime, out Vector3 pos, out float yaw, out byte animId, out byte animSeq)
    {
        pos = Vector3.zero; yaw = 0; animId = 0; animSeq = 0;
        if (entries.Count == 0) return false;

        Entry first = entries[0];
        Entry last = entries[^1];

        if (renderTime <= first.T) { Fill(first, out pos, out yaw, out animId, out animSeq); return true; }
        // Plus aucun snapshot "futur" (retard ou pertes) : on garde la dernière position connue.
        // Alternative possible (à discuter dans le rapport) : extrapoler avec la dernière vitesse.
        if (renderTime >= last.T) { Fill(last, out pos, out yaw, out animId, out animSeq); return true; }

        for (int i = 0; i < entries.Count - 1; i++)
        {
            Entry a = entries[i], b = entries[i + 1];
            if (renderTime >= a.T && renderTime < b.T)
            {
                float alpha = (float)((renderTime - a.T) / (b.T - a.T));
                pos = Vector3.Lerp(a.Pos, b.Pos, alpha);
                yaw = Mathf.LerpAngle(a.Yaw, b.Yaw, alpha);
                animId = a.AnimId; animSeq = a.AnimSeq;
                return true;
            }
        }
        Fill(last, out pos, out yaw, out animId, out animSeq);
        return true;
    }

    private static void Fill(Entry e, out Vector3 pos, out float yaw, out byte animId, out byte animSeq)
    {
        pos = e.Pos; yaw = e.Yaw; animId = e.AnimId; animSeq = e.AnimSeq;
    }
}

/// <summary>
/// Ajouté à chaque joueur par NetworkingManager.
///
/// JOUEUR LOCAL (option "hybride") : il se déplace lui-même, avec ses contrôles habituels
///   (Entity/Player, sans aucun délai), et ce composant envoie sa position au serveur en UDP.
/// JOUEUR DISTANT : Entity est désactivé ; ce composant place le personnage à la position
///   interpolée calculée à partir des snapshots du serveur.
/// </summary>
public class NetPlayerSync : MonoBehaviour
{
    private GameClient client;
    private NPlayer nPlayer;
    private CharacterController controller;
    private bool isLocal;

    // joueur local
    private float sendTimer;
    private Vector3 lastSentPos;

    // joueur distant
    private readonly SnapshotBuffer buffer = new();

    public byte NetId => nPlayer.NetId;
    public bool IsLocal => isLocal;

    public void Initialize(GameClient gameClient, NPlayer player, bool local)
    {
        client = gameClient;
        nPlayer = player;
        isLocal = local;
        TryGetComponent(out controller);
        lastSentPos = transform.position;
    }

    private static double Now => NetClock.NowUs / 1000000.0;

    // Appelé par NetworkingManager quand un snapshot contient ce joueur
    public void OnSnapshot(PlayerSnapshot s)
    {
        if (isLocal) return; // notre propre position : c'est nous qui commandons
        buffer.Add(Now, new Vector3(s.X, s.Y, s.Z), s.Yaw, s.AnimId, s.AnimSeq);
    }

    private void LateUpdate()
    {
        if (isLocal) SendLocalState();
        else ApplyRemoteState();
    }

    private void SendLocalState()
    {
        float interval = 1f / Mathf.Max(1, NetConfig.ClientSendRateHz);
        sendTimer += Time.unscaledDeltaTime;
        if (sendTimer < interval) return;
        sendTimer = Mathf.Min(sendTimer - interval, interval); // pas de rafale après un gel

        Vector3 p = transform.position;
        Vector3 horizontal = p - lastSentPos;
        horizontal.y = 0;

        // Grand saut horizontal entre deux envois = téléportation (retour au centre après une chute).
        // On le signale au serveur, qui l'accepte seulement si le joueur était bien tombé dans le vide.
        byte flags = horizontal.sqrMagnitude > 9f ? StateFlags.Respawn : (byte)0;
        lastSentPos = p;

        client.SendPlayerState(p.x, p.y, p.z, transform.eulerAngles.y,
            nPlayer.CurrentAnimId, nPlayer.AnimSeq, flags);
    }

    private void ApplyRemoteState()
    {
        if (buffer.Count == 0) return;

        double renderTime = Now - NetConfig.InterpolationDelaySec;
        if (!buffer.Sample(renderTime, out Vector3 pos, out float yaw, out byte animId, out byte animSeq))
            return;

        transform.SetPositionAndRotation(pos, Quaternion.Euler(0, yaw, 0));
        nPlayer.ApplyRemoteAnim(animId, animSeq);
    }

    /// <summary>Le serveur a refusé notre position : on revient à la dernière position valide.</summary>
    public void Teleport(Vector3 position)
    {
        if (controller != null) controller.enabled = false; // sinon le CharacterController annule le déplacement
        transform.position = position;
        if (controller != null) controller.enabled = true;
        lastSentPos = position; // ce retour ne doit pas être pris pour un "respawn"
    }
}
