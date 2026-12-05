using UnityEngine;

public abstract class SpawnableBonus : MonoBehaviour
{
    /// <summary>0 = objet local (mode solo). Sinon, identifiant attribué par le serveur.</summary>
    [HideInInspector] public ushort NetItemId;

    private bool consumed;

    private void Start()
    {
        if (Physics.Raycast(transform.position, Vector3.down, out RaycastHit hit, 5))
            transform.position = hit.point + Vector3.up; // Adjust position to be above the ground
        else
            Destroy(gameObject); // Destroy if no ground is found
    }

    private void OnTriggerEnter(Collider other)
    {
        if (consumed || !other.gameObject.TryGetComponent(out Entity e))
            return;

        // MODE SOLO : comportement d'origine.
        // En MULTIJOUEUR (nPlayer != null), rien ne se passe ici : c'est NetworkingManager qui détecte
        // la proximité du joueur local et envoie une demande au serveur (voir PickupLoop).
        // On ne dépend donc plus de la physique des colliders pour le ramassage.
        if (e.nPlayer == null)
        {
            consumed = true;
            ApplyBonus(e);
            Destroy(gameObject);
        }
    }

    void OnDisable()
    {
        if (GameManager.Instance != null && GameManager.Instance.SpawnedTreasures.Contains(transform))
            GameManager.Instance.SpawnedTreasures.Remove(transform); // Remove from the list of spawned treasures when disabled
    }

    protected abstract void ApplyBonus(Entity e);
}
