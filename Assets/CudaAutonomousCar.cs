using UnityEngine;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using System.Diagnostics;

public class CudaAutonomousCar : MonoBehaviour
{
    const string DllName = "CudaProjesi";

    [DllImport(DllName)]
    private static extern float RunCudaLiDAR(
        float carX, float carY,
        float[] h_obsX, float[] h_obsY,
        float[] h_halfW, float[] h_halfD,
        float[] h_rayDistances, int obstacleCount, int rayCount
    );

    [DllImport(DllName)]
    private static extern void CleanupCudaLiDAR();

    [Header("LiDAR ve GPU Ayarları")]
    public int rayCount = 360;
    public float safeDistance = 5.0f;
    public float carPadding = 0.45f;
    public float steerSmoothSpeed = 8.0f;
    public bool runCpuBenchmark = true;

    [Header("Debug ve Telemetri")]
    public bool showLidarRays = true;
    public KeyCode toggleRaysKey = KeyCode.L;
    public bool showTelemetryHUD = true;
    public KeyCode toggleHudKey = KeyCode.H;

    [Header("Güzergah Ayarları")]
    public List<Transform> waypoints;
    public float waypointReachDistance = 2.0f;
    private int currentWaypointIndex = 0;

    [Header("Araç Hareket Ayarları")]
    private Rigidbody rb;
    public float maxSpeed = 6f;
    public float rotationSpeed = 420f;

    private int lockedAvoidSign = 0;
    private Vector3 smoothedDesiredDir;

    private float lastGpuKernelMs = 0f;
    private float lastGpuTotalMs = 0f;
    private float lastCpuMs = 0f;
    private float lastFrontMinDist = 50f;
    private int activeObstacleCount = 0;
    private readonly Stopwatch sw = new Stopwatch();

    void Start()
    {
        rb = GetComponent<Rigidbody>();
        if (rb != null)
        {
            rb.constraints = RigidbodyConstraints.FreezeRotationX | RigidbodyConstraints.FreezeRotationZ | RigidbodyConstraints.FreezePositionY;
            rb.useGravity = false;
        }

        Collider col = GetComponent<Collider>();
        if (col != null)
        {
            col.isTrigger = true;
        }

        smoothedDesiredDir = transform.forward;
    }

    void Update()
    {
        HandleDebugToggles();
    }

    private void HandleDebugToggles()
    {
        if (Input.GetKeyDown(toggleRaysKey))
        {
            showLidarRays = !showLidarRays;
        }

        if (Input.GetKeyDown(toggleHudKey))
        {
            showTelemetryHUD = !showTelemetryHUD;
        }
    }

    void FixedUpdate()
    {
        GameObject[] obstacleObjects = GameObject.FindGameObjectsWithTag("Respawn");
        List<Vector2> validPositions = new List<Vector2>(obstacleObjects.Length);
        List<Vector2> validExtents = new List<Vector2>(obstacleObjects.Length);

        for (int i = 0; i < obstacleObjects.Length; i++)
        {
            GameObject obj = obstacleObjects[i];
            if (obj == this.gameObject) continue;

            Vector3 pos = obj.transform.position;
            validPositions.Add(new Vector2(pos.x, pos.z));

            Collider obsCol = obj.GetComponent<Collider>();
            if (obsCol != null)
            {
                Vector3 ext = obsCol.bounds.extents;
                validExtents.Add(new Vector2(Mathf.Max(0.1f, ext.x) + carPadding, Mathf.Max(0.1f, ext.z) + carPadding));
            }
            else
            {
                Vector3 scale = obj.transform.lossyScale * 0.5f;
                validExtents.Add(new Vector2(Mathf.Max(0.1f, scale.x) + carPadding, Mathf.Max(0.1f, scale.z) + carPadding));
            }
        }

        activeObstacleCount = validPositions.Count;
        float[] obsX = new float[activeObstacleCount];
        float[] obsY = new float[activeObstacleCount];
        float[] halfW = new float[activeObstacleCount];
        float[] halfD = new float[activeObstacleCount];

        for (int i = 0; i < activeObstacleCount; i++)
        {
            obsX[i] = validPositions[i].x;
            obsY[i] = validPositions[i].y;
            halfW[i] = validExtents[i].x;
            halfD[i] = validExtents[i].y;
        }

        float carX = transform.position.x;
        float carY = transform.position.z;
        float[] rayDistances = new float[rayCount];

        try
        {
            sw.Restart();
            if (activeObstacleCount > 0)
            {
                lastGpuKernelMs = RunCudaLiDAR(carX, carY, obsX, obsY, halfW, halfD, rayDistances, activeObstacleCount, rayCount);
            }
            else
            {
                lastGpuKernelMs = 0f;
                for (int i = 0; i < rayCount; i++) rayDistances[i] = 50f;
            }
            sw.Stop();
            lastGpuTotalMs = (float)sw.Elapsed.TotalMilliseconds;

            if (runCpuBenchmark && activeObstacleCount > 0)
            {
                sw.Restart();
                RunCpuLiDARBenchmark(carX, carY, obsX, obsY, halfW, halfD, activeObstacleCount, rayCount, 50f);
                sw.Stop();
                lastCpuMs = (float)sw.Elapsed.TotalMilliseconds;
            }

            float frontMinDist = float.MaxValue;
            float leftMinDist = float.MaxValue;
            float rightMinDist = float.MaxValue;
            float leftSum = 0f;
            float rightSum = 0f;

            int drawStep = Mathf.Max(1, rayCount / 180);

            for (int i = 0; i < rayCount; i++)
            {
                float worldAngleDeg = i * (360.0f / rayCount);
                float worldAngleRad = worldAngleDeg * Mathf.Deg2Rad;
                Vector3 worldDir = new Vector3(Mathf.Sin(worldAngleRad), 0f, Mathf.Cos(worldAngleRad));

                if (showLidarRays && i % drawStep == 0)
                {
                    Color rayColor = Color.green;
                    if (rayDistances[i] < safeDistance)
                        rayColor = Color.red;
                    else if (rayDistances[i] < 49.0f)
                        rayColor = Color.yellow;

                    UnityEngine.Debug.DrawRay(transform.position, worldDir * rayDistances[i], rayColor);
                }

                float relativeAngle = Vector3.SignedAngle(transform.forward, worldDir, Vector3.up);

                // Sadece tampon hizasındaki dar ön koridor (-22 ile +22 derece)
                if (Mathf.Abs(relativeAngle) <= 22f)
                {
                    if (rayDistances[i] < frontMinDist)
                        frontMinDist = rayDistances[i];
                }
                else if (relativeAngle < -22f && relativeAngle >= -100f)
                {
                    leftSum += rayDistances[i];
                    if (rayDistances[i] < leftMinDist) leftMinDist = rayDistances[i];
                }
                else if (relativeAngle > 22f && relativeAngle <= 100f)
                {
                    rightSum += rayDistances[i];
                    if (rayDistances[i] < rightMinDist) rightMinDist = rayDistances[i];
                }
            }

            lastFrontMinDist = frontMinDist;

            // Waypoint hedef yönü
            Vector3 targetDirection = transform.forward;
            if (waypoints != null && waypoints.Count > 0)
            {
                Transform targetWaypoint = waypoints[currentWaypointIndex];
                if (targetWaypoint != null)
                {
                    Vector3 targetPosFlat = new Vector3(
                        targetWaypoint.position.x,
                        transform.position.y,
                        targetWaypoint.position.z
                    );

                    if (showLidarRays)
                    {
                        UnityEngine.Debug.DrawLine(transform.position, targetPosFlat, Color.blue);
                    }

                    if (Vector3.Distance(transform.position, targetPosFlat) < waypointReachDistance)
                    {
                        currentWaypointIndex = (currentWaypointIndex + 1) % waypoints.Count;
                        targetWaypoint = waypoints[currentWaypointIndex];
                        targetPosFlat = new Vector3(targetWaypoint.position.x, transform.position.y, targetWaypoint.position.z);
                    }

                    Vector3 toTarget = targetPosFlat - transform.position;
                    toTarget.y = 0f;
                    if (toTarget.sqrMagnitude > 0.001f)
                        targetDirection = toTarget.normalized;
                }
            }

            Vector3 desiredDir = targetDirection;

            // Ön koridorda engel varsa aracın MEVCUT yönüne göre açık tarafa kır
            if (frontMinDist < safeDistance)
            {
                if (lockedAvoidSign == 0)
                {
                    lockedAvoidSign = (leftSum >= rightSum) ? -1 : 1;
                }

                float urgency = 1f - Mathf.Clamp01(frontMinDist / safeDistance);
                float avoidAngle = lockedAvoidSign * Mathf.Lerp(35f, 65f, urgency);
                desiredDir = (Quaternion.Euler(0f, avoidAngle, 0f) * transform.forward).normalized;
            }
            else
            {
                lockedAvoidSign = 0;

                // Engel yanımızdan geçerken hedefe erken dönüp köşeye sürtmesini önle
                float targetAngle = Vector3.SignedAngle(transform.forward, targetDirection, Vector3.up);
                if (targetAngle < -10f && leftMinDist < 2.2f)
                    desiredDir = transform.forward;
                else if (targetAngle > 10f && rightMinDist < 2.2f)
                    desiredDir = transform.forward;
            }

            // Hedef yön vektörünü yumuşatarak ani geçiş titremesini azalt
            smoothedDesiredDir = Vector3.Slerp(smoothedDesiredDir, desiredDir, Time.fixedDeltaTime * steerSmoothSpeed).normalized;

            Quaternion targetRotation = Quaternion.LookRotation(smoothedDesiredDir, Vector3.up);

            float angleToDesired = Vector3.Angle(transform.forward, smoothedDesiredDir);
            float turnSpeedFactor = Mathf.Clamp01(1f - (angleToDesired / 90f));
            float currentSpeed = Mathf.Lerp(maxSpeed * 0.2f, maxSpeed, turnSpeedFactor);

            transform.rotation = Quaternion.RotateTowards(
                transform.rotation,
                targetRotation,
                rotationSpeed * Time.fixedDeltaTime
            );

            Vector3 moveVel = transform.forward * currentSpeed;
            rb.linearVelocity = new Vector3(moveVel.x, 0f, moveVel.z);
        }
        catch (System.DllNotFoundException)
        {
            UnityEngine.Debug.LogError("CUDA DLL bulunamadı!");
        }
        catch (System.EntryPointNotFoundException)
        {
            UnityEngine.Debug.LogError("DLL imzası uyuşmuyor!");
        }
    }

    private void RunCpuLiDARBenchmark(
        float carX, float carY,
        float[] obsX, float[] obsY, float[] halfW, float[] halfD,
        int obsCount, int rays, float maxRange)
    {
        for (int r = 0; r < rays; r++)
        {
            float angle = r * (360.0f / rays) * Mathf.Deg2Rad;
            float dirX = Mathf.Sin(angle);
            float dirY = Mathf.Cos(angle);
            float invDirX = Mathf.Abs(dirX) > 1e-6f ? 1.0f / dirX : (dirX >= 0f ? 1e6f : -1e6f);
            float invDirY = Mathf.Abs(dirY) > 1e-6f ? 1.0f / dirY : (dirY >= 0f ? 1e6f : -1e6f);

            float minDist = maxRange;
            for (int i = 0; i < obsCount; i++)
            {
                float tx1 = (obsX[i] - halfW[i] - carX) * invDirX;
                float tx2 = (obsX[i] + halfW[i] - carX) * invDirX;
                float tmin = Mathf.Min(tx1, tx2);
                float tmax = Mathf.Max(tx1, tx2);

                float ty1 = (obsY[i] - halfD[i] - carY) * invDirY;
                float ty2 = (obsY[i] + halfD[i] - carY) * invDirY;
                tmin = Mathf.Max(tmin, Mathf.Min(ty1, ty2));
                tmax = Mathf.Min(tmax, Mathf.Max(ty1, ty2));

                if (tmax >= Mathf.Max(0f, tmin) && tmin < minDist)
                {
                    minDist = tmin > 0f ? tmin : 0f;
                }
            }
        }
    }

    private GUIStyle hudLabelStyle;

    void OnGUI()
    {
        if (!showTelemetryHUD) return;

        if (hudLabelStyle == null)
        {
            hudLabelStyle = new GUIStyle(GUI.skin.label);
            hudLabelStyle.wordWrap = true;
            hudLabelStyle.richText = true;
        }

        float speed = rb != null ? rb.linearVelocity.magnitude : 0f;
        float speedKmh = speed * 3.6f;
        string state = lastFrontMinDist < safeDistance ? "AVOIDING OBSTACLE" : "WAYPOINT TRACKING";
        string frontText = lastFrontMinDist > 49f ? "Açık (>50m)" : $"{lastFrontMinDist:F2} m";
        int wpTotal = waypoints != null ? waypoints.Count : 0;

        float panelWidth = Mathf.Min(360f, Screen.width - 30f);
        if (panelWidth < 180f) return;

        GUILayout.BeginArea(new Rect(15, 15, panelWidth, 260));
        GUILayout.BeginVertical("box");

        GUILayout.Label("<b>CUDA Autonomous LiDAR Telemetry</b>", hudLabelStyle);
        GUILayout.Space(4);
        GUILayout.Label($"Durum: {state}", hudLabelStyle);
        GUILayout.Label($"Hız: {speed:F2} m/s ({speedKmh:F1} km/h) | WP: {currentWaypointIndex + 1}/{wpTotal}", hudLabelStyle);
        GUILayout.Label($"Ön Engel: {frontText}", hudLabelStyle);
        GUILayout.Label($"Işın: {rayCount} | Engel: {activeObstacleCount}", hudLabelStyle);
        GUILayout.Label($"GPU Kernel: {lastGpuKernelMs:F4} ms | Toplam: {lastGpuTotalMs:F3} ms", hudLabelStyle);

        if (runCpuBenchmark && lastGpuTotalMs > 0.0001f)
        {
            float speedup = lastCpuMs / lastGpuTotalMs;
            GUILayout.Label($"CPU: {lastCpuMs:F3} ms | Speedup: {speedup:F1}x", hudLabelStyle);
        }
        else
        {
            GUILayout.Label("CPU Benchmark: Kapalı", hudLabelStyle);
        }

        GUILayout.Space(4);
        GUILayout.Label($"[{toggleRaysKey}] Rays: {(showLidarRays ? "ON" : "OFF")} | [{toggleHudKey}] HUD: ON", hudLabelStyle);

        GUILayout.EndVertical();
        GUILayout.EndArea();
    }

    void OnDestroy()
    {
        try { CleanupCudaLiDAR(); } catch { }
    }

    void OnDrawGizmos()
    {
        if (waypoints == null || waypoints.Count == 0) return;

        Gizmos.color = Color.yellow;
        for (int i = 0; i < waypoints.Count; i++)
        {
            if (waypoints[i] == null) continue;
            Gizmos.DrawSphere(waypoints[i].position, 0.4f);

            Transform next = waypoints[(i + 1) % waypoints.Count];
            if (next != null)
            {
                Gizmos.DrawLine(waypoints[i].position, next.position);
            }
        }
    }
}