// ReplaySafetyScenario.cs - offline 3D replay, in the digital twin, of one safety scenario exported by
// cobra_humaninteraction/Evaluation/safety_sim/render_demo.py (out/demo/<scenario>.csv, one row every 0.1 s).
// Not real time: it plays back what the Python simulator computed (human = Rokoko mocap mapped to the twin floor frame,
// virtual CDPR running the placeholder T1 trajectory, human prediction over the 1 s horizon, predicted crossing, robot command).
//
// Scenarios (Points slides 62, 63, 73 and scenario.tex):
//   A  nominal, seated inspection: no crossing, the robot keeps going
//   B  operator walks around the table: close, no crossing
//   C  operator walks towards the door across the T1 corridor:
//      C0 no safety layer (reference, real contact shown in red), C1 robot stops, C2 robot rises over the person
//
// Setup: add to an empty GameObject of the twin scene (Unity frame, y up, metres; the CSV is already in it).
//   - csvFolder + scenario: which CSV to play.
//   - avatar (optional): a Humanoid Animator. It is posed every frame from the CSV joint positions (its Animator is switched off).
//     Without one, a stick figure is drawn.
//   - cdpr (optional): the scene's CableRobot. Its platform is moved to the CSV robot position and it draws its own cables.
//     Without one, a cylinder platform and 4 cables to frameTopCorners are drawn.
//   - record: writes <outputFolder>/<scenario>.avi (MJPEG, plays in VLC/ffmpeg) of the Game view at videoFps, stepped on the
//     scenario clock, so the video always plays at real speed whatever the editor frame rate.
// Keys: Space = pause, R = restart, N = next scenario.
// The robot geometry and T1 are PLACEHOLDERS until the robot team gives the real CDPR (same values as sim.py).
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;

[DefaultExecutionOrder(-100)]   // before CableRobot.Update, so the cables follow the platform in the same frame
public class ReplaySafetyScenario : MonoBehaviour
{
    public enum Scenario { A_nominal_seated, B_around_table, C0_towards_door_no_safety, C1_towards_door_stop, C2_towards_door_rise }

    [Header("Input")]
    public string csvFolder = "C:/Users/vdmontanacuellar/Documents/Daniel/cobra_humaninteraction/Evaluation/safety_sim/out/demo";
    public Scenario scenario = Scenario.C1_towards_door_stop;
    public float playbackSpeed = 1f;
    public bool loop = true;

    [Header("Scene objects (optional)")]
    public Animator avatar;                 // Humanoid; posed from the CSV joints
    public Vector3 avatarHipOffset = Vector3.zero;
    public CableRobot cdpr;                 // scene CDPR; its platform follows the CSV
    public Vector3 platformOffset = Vector3.zero;   // CSV robot_y = platform BOTTOM height; add the pivot offset of your platform here
    public bool moveCdprAnchorsToFrame = true;      // put the CableRobot's 4 anchors on frameTopCorners (the simulated frame)

    [Header("Placeholder robot (frame also used for the CableRobot anchors)")]
    public float platformRadius = 0.35f;
    public Vector3[] frameTopCorners = {
        new Vector3(-5.3f, 3.2f, -8.6f), new Vector3(-0.7f, 3.2f, -8.6f),
        new Vector3(-0.7f, 3.2f, -4.0f), new Vector3(-5.3f, 3.2f, -4.0f) };
    public float carryHeight = 1.20f;       // sim.py CARRY_H
    public Vector3[] initialTrajectory = {  // sim.py T1_WAYPOINTS (BIN, CORNER, DEST_A) at CARRY_H
        new Vector3(-1.2f, 1.2f, -7.8f), new Vector3(-1.2f, 1.2f, -4.6f), new Vector3(-4.9f, 1.2f, -4.6f) };

    [Header("Safety display (sim.py values)")]
    public float humanRadius = 0.30f;       // R_HUMAN
    public float humanTop = 1.95f;          // HUMAN_TOP: platform bottom above it = no contact
    public bool showLabels = true;

    [Header("Video")]
    public bool record = false;
    public string outputFolder = "C:/Users/vdmontanacuellar/Documents/Daniel/cobra_humaninteraction/docs/ptzcameras/safety_unity";
    public float videoFps = 25f;
    public int jpegQuality = 90;

    const float Dt = 0.1f;                  // CSV row period
    static readonly Color Green = new Color(0.17f, 0.63f, 0.17f), Blue = new Color(0.12f, 0.47f, 0.71f),
                          Orange = new Color(1f, 0.5f, 0.05f), Red = new Color(0.84f, 0.15f, 0.16f);

    static readonly string[][] Edges = {
        new[]{"hip","spine"}, new[]{"spine","chest"}, new[]{"chest","neck"}, new[]{"neck","head"},
        new[]{"chest","leftShoulder"}, new[]{"leftShoulder","leftUpperArm"}, new[]{"leftUpperArm","leftLowerArm"}, new[]{"leftLowerArm","leftHand"},
        new[]{"chest","rightShoulder"}, new[]{"rightShoulder","rightUpperArm"}, new[]{"rightUpperArm","rightLowerArm"}, new[]{"rightLowerArm","rightHand"},
        new[]{"hip","leftUpLeg"}, new[]{"leftUpLeg","leftLeg"}, new[]{"leftLeg","leftFoot"}, new[]{"leftFoot","leftToe"},
        new[]{"hip","rightUpLeg"}, new[]{"rightUpLeg","rightLeg"}, new[]{"rightLeg","rightFoot"}, new[]{"rightFoot","rightToe"} };

    // Avatar bones aimed at their child joint, parents first. (Rokoko joint, Unity bone, Rokoko child joint, Unity child bone)
    static readonly (string j, HumanBodyBones b, string cj, HumanBodyBones cb)[] Aims = {
        ("spine", HumanBodyBones.Spine, "chest", HumanBodyBones.Chest),
        ("chest", HumanBodyBones.Chest, "neck", HumanBodyBones.Neck),
        ("neck", HumanBodyBones.Neck, "head", HumanBodyBones.Head),
        ("leftShoulder", HumanBodyBones.LeftShoulder, "leftUpperArm", HumanBodyBones.LeftUpperArm),
        ("leftUpperArm", HumanBodyBones.LeftUpperArm, "leftLowerArm", HumanBodyBones.LeftLowerArm),
        ("leftLowerArm", HumanBodyBones.LeftLowerArm, "leftHand", HumanBodyBones.LeftHand),
        ("rightShoulder", HumanBodyBones.RightShoulder, "rightUpperArm", HumanBodyBones.RightUpperArm),
        ("rightUpperArm", HumanBodyBones.RightUpperArm, "rightLowerArm", HumanBodyBones.RightLowerArm),
        ("rightLowerArm", HumanBodyBones.RightLowerArm, "rightHand", HumanBodyBones.RightHand),
        ("leftUpLeg", HumanBodyBones.LeftUpperLeg, "leftLeg", HumanBodyBones.LeftLowerLeg),
        ("leftLeg", HumanBodyBones.LeftLowerLeg, "leftFoot", HumanBodyBones.LeftFoot),
        ("leftFoot", HumanBodyBones.LeftFoot, "leftToe", HumanBodyBones.LeftToes),
        ("rightUpLeg", HumanBodyBones.RightUpperLeg, "rightLeg", HumanBodyBones.RightLowerLeg),
        ("rightLeg", HumanBodyBones.RightLowerLeg, "rightFoot", HumanBodyBones.RightFoot),
        ("rightFoot", HumanBodyBones.RightFoot, "rightToe", HumanBodyBones.RightToes) };

    readonly List<float[]> rows = new List<float[]>();
    readonly Dictionary<string, int> col = new Dictionary<string, int>();
    float clock; bool paused; int lastRow = -1;
    readonly List<Vector3> trail = new List<Vector3>();
    readonly List<Vector3> predTrail = new List<Vector3>();

    // visuals
    GameObject root, platform, humanDisc, contactDisc, crossFloor, crossRobot;
    LineRenderer[] bones, cables; LineRenderer executed, initial, predLine, crossLink;
    Renderer cdprRenderer;

    // avatar
    Transform hips; Quaternion hipsRest; Quaternion hipsFrameRest;
    readonly List<(Transform t, Transform c, int a)> aimBones = new List<(Transform, Transform, int)>();
    readonly Dictionary<Transform, Quaternion> restLocal = new Dictionary<Transform, Quaternion>();

    // video
    MjpegAviWriter writer; int savedCaptureFramerate;

    // ------------------------------------------------------------------------------------------------

    void Start()
    {
        root = new GameObject("SafetyScenarioVisuals"); root.transform.parent = transform;
        BuildVisuals();
        SetupAvatar();
        if (cdpr != null)
        {
            cdpr.followTarget = false;
            if (moveCdprAnchorsToFrame)
                for (int i = 0; i < Mathf.Min(4, cdpr.anchors.Length, frameTopCorners.Length); i++)
                    if (cdpr.anchors[i] != null) cdpr.anchors[i].position = frameTopCorners[i];
        }
        Load();
    }

    void Load()
    {
        string path = Path.Combine(csvFolder, scenario + ".csv");
        rows.Clear(); col.Clear(); trail.Clear(); clock = 0; lastRow = -1;
        if (!File.Exists(path)) { Debug.LogError("ReplaySafetyScenario: no file " + path); enabled = false; return; }
        var lines = File.ReadAllLines(path);
        var hdr = lines[0].Split(',');
        for (int i = 0; i < hdr.Length; i++) col[hdr[i].Trim()] = i;
        for (int k = 1; k < lines.Length; k++)
        {
            if (string.IsNullOrWhiteSpace(lines[k])) continue;
            var p = lines[k].Split(','); var v = new float[p.Length];
            for (int i = 0; i < p.Length; i++) v[i] = float.Parse(p[i], NumberStyles.Float, CultureInfo.InvariantCulture);
            rows.Add(v);
        }
        Debug.Log($"ReplaySafetyScenario: {scenario}, {rows.Count} rows ({rows.Count * Dt:0.0} s)");
        StartRecording();
    }

    // ---------------- visuals ----------------

    LineRenderer NewLine(string name, Color c, float w)
    {
        var go = new GameObject(name); go.transform.parent = root.transform;
        var lr = go.AddComponent<LineRenderer>();
        lr.material = new Material(Shader.Find("Sprites/Default")); lr.startColor = lr.endColor = c;
        lr.startWidth = lr.endWidth = w; lr.positionCount = 0; lr.numCapVertices = 2; return lr;
    }

    GameObject NewPrim(string name, PrimitiveType type, Vector3 scale, Color c)
    {
        var go = GameObject.CreatePrimitive(type); go.name = name; go.transform.parent = root.transform;
        Destroy(go.GetComponent<Collider>());
        go.transform.localScale = scale;
        var m = new Material(Shader.Find("Sprites/Default")) { color = c };   // unlit, same look in every render pipeline
        go.GetComponent<Renderer>().material = m;
        return go;
    }

    static void SetColor(GameObject go, Color c) => go.GetComponent<Renderer>().material.color = c;

    void BuildVisuals()
    {
        float contact = humanRadius + platformRadius;
        humanDisc = NewPrim("humanFootprint", PrimitiveType.Cylinder, new Vector3(2 * humanRadius, 0.005f, 2 * humanRadius), new Color(Green.r, Green.g, Green.b, 0.35f));
        contactDisc = NewPrim("realContact", PrimitiveType.Cylinder, new Vector3(2 * contact, humanTop / 2, 2 * contact), new Color(Red.r, Red.g, Red.b, 0.35f));
        crossFloor = NewPrim("predictedCrossingFloor", PrimitiveType.Cylinder, new Vector3(2 * contact, 0.005f, 2 * contact), new Color(Red.r, Red.g, Red.b, 0.55f));
        crossRobot = NewPrim("predictedCrossingRobot", PrimitiveType.Sphere, Vector3.one * 0.25f, Red);
        crossLink = NewLine("predictedCrossingLink", Red, 0.02f);
        if (cdpr == null)
        {
            platform = NewPrim("placeholderPlatform", PrimitiveType.Cylinder, new Vector3(2 * platformRadius, 0.125f, 2 * platformRadius), Blue);
            cables = new LineRenderer[frameTopCorners.Length];
            for (int i = 0; i < cables.Length; i++) cables[i] = NewLine("cable" + i, Color.black, 0.012f);
        }
        else if (cdpr.platform != null) cdprRenderer = cdpr.platform.GetComponentInChildren<Renderer>();
        initial = NewLine("initialTrajectoryT1", new Color(0.55f, 0.55f, 0.55f), 0.03f);
        initial.positionCount = initialTrajectory.Length; initial.SetPositions(initialTrajectory);
        executed = NewLine("executedTrajectory", Blue, 0.045f);
        predLine = NewLine("predictedHumanHorizon", Green, 0.035f);
        if (avatar == null)
        {
            bones = new LineRenderer[Edges.Length];
            for (int i = 0; i < Edges.Length; i++) bones[i] = NewLine("bone" + i, Green, 0.04f);
        }
    }

    // ---------------- avatar ----------------

    void SetupAvatar()
    {
        if (avatar == null) return;
        if (!avatar.isHuman) { Debug.LogError("ReplaySafetyScenario: avatar is not Humanoid, stick figure used"); avatar = null; BuildStick(); return; }
        hips = avatar.GetBoneTransform(HumanBodyBones.Hips);
        var lUp = avatar.GetBoneTransform(HumanBodyBones.LeftUpperLeg); var rUp = avatar.GetBoneTransform(HumanBodyBones.RightUpperLeg);
        var sp = avatar.GetBoneTransform(HumanBodyBones.Spine);
        hipsRest = hips.rotation;
        hipsFrameRest = Frame(lUp.position, rUp.position, hips.position, sp.position);
        for (int i = 0; i < Aims.Length; i++)
        {
            var t = avatar.GetBoneTransform(Aims[i].b); var c = avatar.GetBoneTransform(Aims[i].cb);
            if (t == null || c == null) continue;   // optional bones (Chest, Neck, Shoulders, Toes) may be missing
            aimBones.Add((t, c, i)); restLocal[t] = t.localRotation;
        }
        avatar.enabled = false;   // the CSV drives the bones, not the Animator
    }

    void BuildStick()
    {
        bones = new LineRenderer[Edges.Length];
        for (int i = 0; i < Edges.Length; i++) bones[i] = NewLine("bone" + i, Green, 0.04f);
    }

    // pelvis frame: right = left hip -> right hip, up = hip -> spine
    static Quaternion Frame(Vector3 lHip, Vector3 rHip, Vector3 hip, Vector3 spine)
    {
        Vector3 right = rHip - lHip, up = spine - hip;
        Vector3 fwd = Vector3.Cross(right, up);
        return Quaternion.LookRotation(fwd, up);
    }

    void PoseAvatar(float[] r)
    {
        foreach (var kv in restLocal) kv.Key.localRotation = kv.Value;
        hips.rotation = Frame(J(r, "leftUpLeg"), J(r, "rightUpLeg"), J(r, "hip"), J(r, "spine")) * Quaternion.Inverse(hipsFrameRest) * hipsRest;
        hips.position = J(r, "hip") + avatarHipOffset;
        foreach (var (t, c, a) in aimBones)
        {
            Vector3 cur = c.position - t.position, want = J(r, Aims[a].cj) - J(r, Aims[a].j);
            if (cur.sqrMagnitude < 1e-8f || want.sqrMagnitude < 1e-8f) continue;
            t.rotation = Quaternion.FromToRotation(cur, want) * t.rotation;
        }
    }

    // ---------------- playback ----------------

    float V(float[] r, string n) => r[col[n]];
    Vector3 J(float[] r, string n) => new Vector3(r[col[n + "_x"]], r[col[n + "_y"]], r[col[n + "_z"]]);

    void Update()
    {
        if (rows.Count == 0) return;
        if (Input.GetKeyDown(KeyCode.Space)) paused = !paused;
        if (Input.GetKeyDown(KeyCode.R)) Restart();
        if (Input.GetKeyDown(KeyCode.N)) { StopRecording(); scenario = (Scenario)(((int)scenario + 1) % 5); Load(); }

        int i = Mathf.Clamp(Mathf.FloorToInt(clock / Dt), 0, rows.Count - 1);
        float a = Mathf.Clamp01(clock / Dt - i);
        var r = rows[i]; var rn = rows[Mathf.Min(i + 1, rows.Count - 1)];
        Show(r, rn, a, i);

        if (!paused) clock += (record ? 1f / videoFps : Time.deltaTime) * playbackSpeed;
        if (clock > rows.Count * Dt)
        {
            if (record) { StopRecording(); record = false; Debug.Log("ReplaySafetyScenario: video done"); }
            if (loop) Restart(); else { clock = rows.Count * Dt; paused = true; }
        }
    }

    void Restart() { clock = 0; lastRow = -1; trail.Clear(); }

    void Show(float[] r, float[] rn, float a, int i)
    {
        // robot (interpolated between the 0.1 s rows so the video is smooth)
        Vector3 rp = Vector3.Lerp(new Vector3(V(r, "robot_x"), V(r, "robot_y"), V(r, "robot_z")),
                                  new Vector3(V(rn, "robot_x"), V(rn, "robot_y"), V(rn, "robot_z")), a);
        int cmd = Mathf.RoundToInt(V(r, "cmd"));
        Color cmdColor = cmd == 1 ? Red : (cmd == 2 ? Orange : Blue);
        if (cdpr != null && cdpr.platform != null)
        {
            cdpr.platform.position = rp + platformOffset;
            if (cdprRenderer != null) cdprRenderer.material.color = cmdColor;
        }
        else
        {
            platform.transform.position = rp + Vector3.up * 0.0625f + platformOffset;
            SetColor(platform, cmdColor);
            for (int c = 0; c < cables.Length; c++) { cables[c].positionCount = 2; cables[c].SetPosition(0, frameTopCorners[c]); cables[c].SetPosition(1, rp + Vector3.up * 0.125f); }
        }
        if (i != lastRow) { if (i < lastRow) trail.Clear(); trail.Add(new Vector3(V(r, "robot_x"), V(r, "robot_y"), V(r, "robot_z"))); lastRow = i; }
        executed.positionCount = trail.Count + 1; executed.SetPositions(trail.ToArray()); executed.SetPosition(trail.Count, rp);

        // human (joints interpolated too)
        var h = new float[r.Length];
        for (int k = 0; k < r.Length; k++) h[k] = float.IsNaN(r[k]) || float.IsNaN(rn[k]) ? r[k] : Mathf.Lerp(r[k], rn[k], a);
        if (avatar != null) PoseAvatar(h);
        else for (int b = 0; b < Edges.Length; b++) { bones[b].positionCount = 2; bones[b].SetPosition(0, J(h, Edges[b][0])); bones[b].SetPosition(1, J(h, Edges[b][1])); }
        var hip = J(h, "hip");
        humanDisc.transform.position = new Vector3(hip.x, 0.005f, hip.z);

        // real contact (what C0 runs into): platform bottom below the head and footprints overlapping
        float sep = new Vector2(hip.x - rp.x, hip.z - rp.z).magnitude;
        bool contact = sep < humanRadius + platformRadius && rp.y < humanTop;
        contactDisc.SetActive(contact);
        if (contact) contactDisc.transform.position = new Vector3(hip.x, humanTop / 2, hip.z);

        // prediction over the horizon (row values, not interpolated: they are decisions taken every 0.1 s)
        float px = V(r, "pred_end_x"), pz = V(r, "pred_end_z");
        bool hasPred = !float.IsNaN(px);
        predLine.positionCount = hasPred ? 2 : 0;
        if (hasPred) { predLine.SetPosition(0, new Vector3(hip.x, 0.02f, hip.z)); predLine.SetPosition(1, new Vector3(px, 0.02f, pz)); }
        bool crossing = V(r, "crossing") > 0.5f && !float.IsNaN(V(r, "cross_x"));
        crossFloor.SetActive(crossing); crossRobot.SetActive(crossing); crossLink.positionCount = crossing ? 2 : 0;
        if (crossing)
        {
            var cf = new Vector3(V(r, "cross_x"), 0.01f, V(r, "cross_z"));
            crossFloor.transform.position = cf;
            crossRobot.transform.position = new Vector3(cf.x, carryHeight, cf.z);
            crossLink.SetPosition(0, cf); crossLink.SetPosition(1, crossRobot.transform.position);
        }
        stateText = $"{Title(scenario)}\nt = {V(r, "t"):0.0} s   robot: {(cmd == 1 ? "STOP" : cmd == 2 ? "RISE (deviation)" : "GO (T1)")}"
                  + (crossing ? "\npredicted crossing within the 1 s horizon" : "")
                  + (contact ? "\nCONTACT" : "");
        stateColor = contact || crossing ? Red : Color.white;
    }

    static string Title(Scenario s)
    {
        switch (s)
        {
            case Scenario.A_nominal_seated: return "A - nominal: seated inspection";
            case Scenario.B_around_table: return "B - planned but unexpected: around the table";
            case Scenario.C0_towards_door_no_safety: return "C0 - towards the door, no safety layer";
            case Scenario.C1_towards_door_stop: return "C1 - towards the door, robot stops";
            default: return "C2 - towards the door, robot rises over the person";
        }
    }

    string stateText = ""; Color stateColor = Color.white; GUIStyle style;

    void OnGUI()
    {
        if (!showLabels) return;
        if (style == null) style = new GUIStyle(GUI.skin.label) { fontSize = Mathf.Max(14, Screen.height / 36), fontStyle = FontStyle.Bold };
        style.normal.textColor = stateColor;
        var sh = new GUIStyle(style); sh.normal.textColor = Color.black;
        GUI.Label(new Rect(22, 22, Screen.width, Screen.height), stateText, sh);
        GUI.Label(new Rect(20, 20, Screen.width, Screen.height), stateText, style);
    }

    // ---------------- video ----------------

    void StartRecording()
    {
        if (!record) return;
        StopRecording();
        Directory.CreateDirectory(outputFolder);
        string path = Path.Combine(outputFolder, scenario + ".avi");
        writer = new MjpegAviWriter(path, Screen.width, Screen.height, videoFps, Debug.Log);
        savedCaptureFramerate = Time.captureFramerate;
        Time.captureFramerate = Mathf.RoundToInt(videoFps);   // one rendered frame per video frame, however slow the editor is
        StartCoroutine(Capture());
        Debug.Log("ReplaySafetyScenario: recording " + path);
    }

    IEnumerator Capture()
    {
        var w = writer;
        while (writer == w && w != null)
        {
            yield return new WaitForEndOfFrame();
            if (writer != w) break;
            var tex = ScreenCapture.CaptureScreenshotAsTexture();
            byte[] jpg = tex.EncodeToJPG(jpegQuality);
            Destroy(tex);
            w.Append(Task.FromResult(jpg), clock / playbackSpeed);
        }
    }

    void StopRecording()
    {
        if (writer == null) return;
        var w = writer; writer = null;
        w.Close();
        Time.captureFramerate = savedCaptureFramerate;
        Debug.Log("ReplaySafetyScenario: wrote " + string.Join(", ", w.Files));
    }

    void OnDisable() => StopRecording();
}
