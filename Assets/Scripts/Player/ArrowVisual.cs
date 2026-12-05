using UnityEngine;

/// <summary>
/// Image d'une flèche simulée par le serveur : elle avance en ligne droite à la même vitesse que
/// sur le serveur. Elle ne détecte aucune collision et n'inflige aucun dégât : c'est le serveur
/// qui décide des touches, puis qui envoie RemoveArrowMessage pour la faire disparaître.
/// </summary>
public class ArrowVisual : MonoBehaviour
{
    private const float Speed = 20f;       // identique à GameServer.ArrowSpeed
    private const float MaxLifetime = 5.5f; // filet de sécurité si le message de suppression se perd

    private Vector3 velocity;

    public void Initialize(Vector3 direction)
    {
        velocity = direction.normalized * Speed;
        Destroy(gameObject, MaxLifetime);
    }

    private void Update() => transform.position += velocity * Time.deltaTime;
}
