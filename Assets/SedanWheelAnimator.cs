using UnityEngine;

public class SedanWheelAnimator : MonoBehaviour
{
    [Header("Ön Direksiyon Pivotları (Sağa-Sola Dönüş)")]
    public Transform flParent;
    public Transform frParent;

    [Header("Tekerlek Meshleri (İleri-Geri Yuvarlanma)")]
    public Transform flWheel;
    public Transform frWheel;
    public Transform rlWheel;
    public Transform rrWheel;

    [Header("Animasyon Ayarları")]
    public float wheelRadius = 0.34f;
    public float maxSteerAngle = 28f;

    private Vector3 lastPosition;
    private Quaternion lastRotation;
    private float currentSteerAngle = 0f;

    void Start()
    {
        lastPosition = transform.position;
        lastRotation = transform.rotation;
    }

    void Update()
    {
        // 1. İleri Hıza Göre Tekerleklerin Yuvarlanması
        Vector3 displacement = transform.position - lastPosition;
        float forwardDistance = Vector3.Dot(displacement, transform.forward);
        float spinAngle = (forwardDistance / (2f * Mathf.PI * wheelRadius)) * 360f;

        if (flWheel != null) flWheel.Rotate(Vector3.right, spinAngle, Space.Self);
        if (frWheel != null) frWheel.Rotate(Vector3.right, spinAngle, Space.Self);
        if (rlWheel != null) rlWheel.Rotate(Vector3.right, spinAngle, Space.Self);
        if (rrWheel != null) rrWheel.Rotate(Vector3.right, spinAngle, Space.Self);

        // 2. Aracın Dönüş Hızına Göre Ön Tekerlek Direksiyon Açısı
        float yawDelta = Mathf.DeltaAngle(lastRotation.eulerAngles.y, transform.eulerAngles.y);
        float targetSteer = Mathf.Clamp(yawDelta * 8f, -maxSteerAngle, maxSteerAngle);
        currentSteerAngle = Mathf.Lerp(currentSteerAngle, targetSteer, Time.deltaTime * 10f);

        if (flParent != null) flParent.localRotation = Quaternion.Euler(0f, currentSteerAngle, 0f);
        if (frParent != null) frParent.localRotation = Quaternion.Euler(0f, currentSteerAngle, 0f);

        lastPosition = transform.position;
        lastRotation = transform.rotation;
    }
}