using UnityEngine;
using TreasureNet;

public abstract class SpawnableBonus : MonoBehaviour
{
    /// <summary>0 = objet local (mode solo). Sinon, identifiant attribué par le serveur.</summary>
    [HideInInspector] public ushort NetItemId;

    private float nextRequestTime;
    private bool consumed;

    private void Start()
    {
        if (Physics.Raycast(transform.position, Vector3.down, out RaycastHit hit, 5))
            transform.position = hit.point + Vector3.up; // Adjust position to be above the ground
        else
            Destroy(gameObject); // Destroy if no ground is found
    }

    private void OnTriggerEnter(Collider other) => Touch(other);

    // Stay : si le serveur a refusé la demande (joueur jugé trop loin), on réessaie toutes les 0,5 s
    private void OnTriggerStay(Collider other) => Touch(other);

    private void Touch(Collider other)
    {
        if (consumed || !other.gameObject.TryGetComponent(out Entity e))
            return;

        // MODE SOLO : comportement d'origine
        if (e.nPlayer == null)
        {
            consumed = true;
            ApplyBonus(e);
            Destroy(gameObject);
            return;
        }

        // MODE MULTIJOUEUR : seul le joueur LOCAL fait une demande, et c'est le serveur qui décide.
        // Ni points, ni effet, ni destruction ici : tout arrive plus tard par les messages du serveur.
        if (e.nPlayer.IsLocalPlayer && NetItemId != 0 && Time.time >= nextRequestTime)
        {
            nextRequestTime = Time.time + 0.5f;
            NetCore.Instance.Client?.RequestPickup(NetItemId);
        }
    }

    void OnDisable()
    {
        if (GameManager.Instance != null && GameManager.Instance.SpawnedTreasures.Contains(transform))
            GameManager.Instance.SpawnedTreasures.Remove(transform); // Remove from the list of spawned treasures when disabled
    }

    protected abstract void ApplyBonus(Entity e);
}
