using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// TINY BOT FLAP (v2) - a boxy retro robot flies through a space station.
/// Drop this ONE script on an empty GameObject in an empty 2D scene and press Play.
/// (Disable or remove any other game script such as CatRacerGame in the same scene.)
///
/// Controls: SPACE / UP / W / mouse click / screen tap = thrust | P or ESC = pause | M = sound | R = restart
/// Pickups: gold bolt = +1 point | cyan shield = survive one hit | purple clock = slow-motion (5 s)
/// Hazards: moving struts (after score 5) and spinning satellite blades (after score 10).
/// Project Settings > Player > Active Input Handling must be "Both" (or Input Manager (Old)).
/// </summary>
[DisallowMultipleComponent]
public class TinyBotFlap : MonoBehaviour
{
    [Header("Tuning (classic Flappy feel)")]
    public float gravity = 24f;
    public float flapSpeed = 8.2f;
    public float startScroll = 3.2f;
    public float maxScroll = 5.5f;
    public float startGap = 3.1f;
    public float minGap = 2.4f;
    public float pipeSpacing = 4.4f;

    // ------------------------------------------------------------------ internals
    enum State { Title, Settings, Playing, Paused, Dead }
    State state, settingsReturn;

    class Pipe
    {
        public Transform t, topT, botT, pick, hazHub, hazBar;
        public float baseGapY, gapY, gapH, amp, freq, phase, age, hazX;
        public int pickType;                 // 0 none, 1 bolt, 2 shield, 3 slow-mo
        public bool scored, taken, moving, hasHaz;
    }
    class Scroller { public Transform t; public float factor, wrap; }
    class Spinner { public Transform t; public float speed; }

    readonly List<Pipe> pipes = new List<Pipe>();
    readonly List<Scroller> scrollers = new List<Scroller>();
    readonly List<Spinner> spinners = new List<Spinner>();
    readonly List<Transform> walkers = new List<Transform>();
    readonly List<SpriteRenderer> stars = new List<SpriteRenderer>();
    readonly List<float> starPh = new List<float>();

    const float GroundTop = -3.8f, Ceil = 4.7f, R = 0.3f;
    const int PO = 20; // sorting-order base for the player

    Sprite sqr, circ, tri;
    Texture2D skyTex;
    GameObject worldRoot;
    Camera cam;
    float halfH = 5f, halfW, viewW, lastAspect;

    Transform playerRoot, flame, antBall, eyeL, eyeR;
    GameObject shieldGO;
    SpriteRenderer flameSR;
    float px, py, vel, scroll, shake, deadTimer, flameTimer, lastGapY, slowTimer, invuln;
    int score, bolts, best;
    bool shield, newBest;
    float toastTimer;
    int toastMedal;
    GUIStyle labelStyle, buttonStyle, sliderStyle, thumbStyle;

    // settings (saved)
    float musicVol = 0.6f, sfxVol = 1f;
    bool movingObstacles = true, powerUps = true, muted;

    // audio
    const int SR = 22050;
    AudioSource musicSrc, sfxSrc;
    AudioClip clipFlap, clipScore, clipBolt, clipHit, clipMusic, clipClick, clipPower, clipBreak, clipMedal;

    // ------------------------------------------------------------------ setup
    void Start()
    {
        Application.targetFrameRate = 60;
        best = PlayerPrefs.GetInt("TBF_best", 0);
        musicVol = PlayerPrefs.GetFloat("TBF_music", 0.6f);
        sfxVol = PlayerPrefs.GetFloat("TBF_sfx", 1f);
        movingObstacles = PlayerPrefs.GetInt("TBF_moving", 1) == 1;
        powerUps = PlayerPrefs.GetInt("TBF_power", 1) == 1;
        muted = PlayerPrefs.GetInt("TBF_mute", 0) == 1;
        AudioListener.volume = muted ? 0f : 1f;
        MakeSprites();
        SetupCamera();
        SetupAudio();
        StartGame(true);
    }

    void SaveSettings()
    {
        PlayerPrefs.SetFloat("TBF_music", musicVol);
        PlayerPrefs.SetFloat("TBF_sfx", sfxVol);
        PlayerPrefs.SetInt("TBF_moving", movingObstacles ? 1 : 0);
        PlayerPrefs.SetInt("TBF_power", powerUps ? 1 : 0);
        PlayerPrefs.SetInt("TBF_mute", muted ? 1 : 0);
        PlayerPrefs.Save();
    }

    void StartGame(bool title)
    {
        if (worldRoot != null) Destroy(worldRoot);
        if (skyTex != null) Destroy(skyTex);
        pipes.Clear(); scrollers.Clear(); spinners.Clear(); walkers.Clear(); stars.Clear(); starPh.Clear();
        worldRoot = new GameObject("World");
        score = 0; bolts = 0; shake = 0f; flameTimer = 0f; lastGapY = 0.5f;
        shield = false; slowTimer = 0f; invuln = 0f; toastTimer = 0f; newBest = false;
        px = -viewW * 0.35f; py = 0.5f; vel = 0f;
        scroll = startScroll;
        state = title ? State.Title : State.Playing;
        if (!title) { vel = flapSpeed; flameTimer = 0.2f; }
        BuildWorld();
        BuildPlayer();
    }

    void BeginPlay()
    {
        state = State.Playing;
        vel = flapSpeed; flameTimer = 0.2f;
        Sfx(clipFlap);
    }

    void SetupCamera()
    {
        cam = Camera.main;
        if (cam == null)
        {
            var go = new GameObject("Main Camera");
            go.tag = "MainCamera";
            cam = go.AddComponent<Camera>();
            go.AddComponent<AudioListener>();
        }
        cam.orthographic = true;
        cam.orthographicSize = halfH;
        cam.transform.position = new Vector3(0, 0, -10);
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = Color.black;
        viewW = halfH * cam.aspect;
        halfW = halfH * 3.2f;   // scenery always covers up to ultra-wide screens
        lastAspect = cam.aspect;
    }

    void MakeSprites()
    {
        var t1 = new Texture2D(4, 4, TextureFormat.RGBA32, false);
        for (int y = 0; y < 4; y++) for (int x = 0; x < 4; x++) t1.SetPixel(x, y, Color.white);
        t1.Apply();
        sqr = Sprite.Create(t1, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f), 4f);

        int cs = 128;
        var t2 = new Texture2D(cs, cs, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear };
        for (int y = 0; y < cs; y++)
            for (int x = 0; x < cs; x++)
            {
                float dx = (x + 0.5f) / cs - 0.5f, dy = (y + 0.5f) / cs - 0.5f;
                float d = Mathf.Sqrt(dx * dx + dy * dy) * 2f;
                t2.SetPixel(x, y, new Color(1, 1, 1, Mathf.Clamp01((1f - d) * cs * 0.5f)));
            }
        t2.Apply();
        circ = Sprite.Create(t2, new Rect(0, 0, cs, cs), new Vector2(0.5f, 0.5f), cs);

        var t3 = new Texture2D(cs, cs, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear };
        for (int y = 0; y < cs; y++)
            for (int x = 0; x < cs; x++)
            {
                float fx = (x + 0.5f) / cs, fy = (y + 0.5f) / cs;
                float edge = ((1f - fy) * 0.5f - Mathf.Abs(fx - 0.5f)) * cs;
                t3.SetPixel(x, y, new Color(1, 1, 1, Mathf.Clamp01(edge)));
            }
        t3.Apply();
        tri = Sprite.Create(t3, new Rect(0, 0, cs, cs), new Vector2(0.5f, 0.5f), cs);
    }

    SpriteRenderer Part(Transform parent, Sprite s, float x, float y, float w, float h, Color c, int order, float rot = 0f)
    {
        var go = new GameObject("p");
        go.transform.SetParent(parent, false);
        go.transform.localPosition = new Vector3(x, y, 0);
        go.transform.localRotation = Quaternion.Euler(0, 0, rot);
        go.transform.localScale = new Vector3(w, h, 1);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = s; sr.color = c; sr.sortingOrder = order;
        return sr;
    }

    // ------------------------------------------------------------------ audio (all synthesized)
    void SetupAudio()
    {
        clipFlap = Sweep("flap", 320f, 640f, 0.09f, 0.22f, 0.15f);
        clipScore = Arp("score", new[] { 880f, 1175f }, 0.06f, 0.22f);
        clipBolt = Arp("bolt", new[] { 1319f, 1760f, 2093f }, 0.05f, 0.22f);
        clipPower = Arp("power", new[] { 523f, 659f, 784f, 1047f, 1319f }, 0.07f, 0.28f);
        clipBreak = Sweep("break", 900f, 150f, 0.3f, 0.4f, 0.35f);
        clipHit = Sweep("hit", 220f, 40f, 0.4f, 0.6f, 0.6f);
        clipMedal = Arp("medal", new[] { 784f, 988f, 1175f, 1568f, 1175f, 1568f }, 0.09f, 0.3f);
        clipClick = Sweep("click", 600f, 900f, 0.07f, 0.25f, 0f);
        clipMusic = MakeMusic();

        musicSrc = gameObject.AddComponent<AudioSource>();
        musicSrc.clip = clipMusic; musicSrc.loop = true; musicSrc.playOnAwake = false;
        musicSrc.volume = musicVol;
        musicSrc.Play();
        sfxSrc = gameObject.AddComponent<AudioSource>();
        sfxSrc.playOnAwake = false;
    }

    static float Sq(float ph) { return (ph - Mathf.Floor(ph)) < 0.5f ? 1f : -1f; }
    static float Tr(float ph) { float p = ph - Mathf.Floor(ph); return 4f * Mathf.Abs(p - 0.5f) - 1f; }

    AudioClip ToClip(string n, float[] d)
    {
        var c = AudioClip.Create(n, d.Length, 1, SR, false);
        c.SetData(d, 0);
        return c;
    }

    AudioClip Sweep(string n, float f0, float f1, float dur, float vol, float noiseMix)
    {
        int len = Mathf.CeilToInt(SR * dur);
        var d = new float[len];
        float ph = 0f;
        for (int i = 0; i < len; i++)
        {
            float u = i / (float)len;
            ph += Mathf.Lerp(f0, f1, u) / SR;
            float w = Mathf.Lerp(Sq(ph) * 0.6f, Random.Range(-1f, 1f), noiseMix);
            d[i] = w * (1f - u) * vol;
        }
        return ToClip(n, d);
    }

    AudioClip Arp(string n, float[] fr, float noteDur, float vol)
    {
        int per = Mathf.CeilToInt(SR * noteDur);
        var d = new float[per * fr.Length];
        for (int k = 0; k < fr.Length; k++)
        {
            float ph = 0f;
            for (int i = 0; i < per; i++)
            {
                ph += fr[k] / SR;
                float env = Mathf.Exp(-3f * i / per);
                d[k * per + i] = (Sq(ph) * 0.5f + Mathf.Sin(ph * 6.2832f) * 0.5f) * env * vol;
            }
        }
        return ToClip(n, d);
    }

    AudioClip MakeMusic()
    {
        // 32 steps, 4 bars: Am - G - F - E. Spacey arpeggio + bass + soft beat.
        float step = 0.15f;
        int steps = 32, per = Mathf.RoundToInt(SR * step);
        var d = new float[per * steps];
        int[] arp = {  0, 3, 7,12, 7, 3, 7,12,   -2, 2, 5,10, 5, 2, 5,10,
                      -4, 0, 3, 8, 3, 0, 3, 8,   -5,-1, 2, 7, 2,-1, 2, 7 };
        int[] bass = { -12, -14, -16, -17 };
        for (int s = 0; s < steps; s++)
        {
            float af = 220f * Mathf.Pow(2f, arp[s] / 12f);
            float bf = 220f * Mathf.Pow(2f, bass[s / 8] / 12f);
            for (int i = 0; i < per; i++)
            {
                int idx = s * per + i;
                float time = idx / (float)SR, t = i / (float)SR;
                float v = Sq(af * time) * 0.09f * Mathf.Exp(-6f * t);
                if (s % 2 == 0) v += Tr(bf * time) * 0.20f * Mathf.Exp(-3f * t);
                if (s % 4 == 0) v += Mathf.Sin(6.2832f * (40f * t + 9.17f * (1f - Mathf.Exp(-12f * t)))) * 0.25f * Mathf.Exp(-8f * t);
                if (s % 2 == 1) v += Random.Range(-1f, 1f) * 0.04f * Mathf.Exp(-40f * t);
                d[idx] = Mathf.Clamp(v, -1f, 1f);
            }
        }
        return ToClip("music", d);
    }

    void Sfx(AudioClip c) { if (c != null && sfxSrc != null) sfxSrc.PlayOneShot(c, sfxVol); }

    void ApplyMusic()
    {
        float f = (state == State.Title || state == State.Playing) ? 1f : 0.35f;
        musicSrc.volume = musicVol * f;
        musicSrc.pitch = slowTimer > 0f ? 0.8f : 1f;
    }

    // ------------------------------------------------------------------ world (space station)
    void BuildWorld()
    {
        Transform root = worldRoot.transform;
        float W = halfW * 2f + 4f;

        // deep-space gradient
        skyTex = new Texture2D(1, 64, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
        for (int y = 0; y < 64; y++)
            skyTex.SetPixel(0, y, Color.Lerp(new Color(0.16f, 0.07f, 0.28f), new Color(0.02f, 0.02f, 0.08f), y / 63f));
        skyTex.Apply();
        var skyGO = new GameObject("Sky");
        skyGO.transform.SetParent(root, false);
        skyGO.transform.localScale = new Vector3(W, (halfH * 2f + 2f) / 64f, 1f);
        var skySR = skyGO.AddComponent<SpriteRenderer>();
        skySR.sprite = Sprite.Create(skyTex, new Rect(0, 0, 1, 64), new Vector2(0.5f, 0.5f), 1f);
        skySR.sortingOrder = -100;

        // twinkling stars (two parallax depths)
        float sw = halfW * 2f + 14f;
        for (int i = 0; i < 70; i++)
        {
            var go = new GameObject("Star");
            go.transform.SetParent(root, false);
            bool near = i % 2 == 0;
            float sz = near ? Random.Range(0.07f, 0.13f) : Random.Range(0.04f, 0.07f);
            go.transform.position = new Vector3(-halfW - 7f + Random.value * sw, Random.Range(-3.6f, 5f), 0);
            stars.Add(Part(go.transform, circ, 0, 0, sz, sz, Color.white, -95));
            starPh.Add(Random.value * 6.28f);
            scrollers.Add(new Scroller { t = go.transform, factor = near ? 0.06f : 0.03f, wrap = sw });
        }

        // ringed planet
        var planet = new GameObject("Planet");
        planet.transform.SetParent(root, false);
        planet.transform.position = new Vector3(viewW * 0.6f, 1.2f, 0);
        Part(planet.transform, circ, 0, 0, 7.2f, 1.3f, new Color(0.9f, 0.75f, 0.55f, 0.45f), -91, 18f);
        Part(planet.transform, circ, 0, 0, 4.6f, 4.6f, new Color(0.85f, 0.42f, 0.3f), -90);
        Color crater = new Color(0.68f, 0.3f, 0.22f);
        Part(planet.transform, circ, -0.9f, 0.7f, 0.8f, 0.8f, crater, -89);
        Part(planet.transform, circ, 0.8f, -0.6f, 0.6f, 0.6f, crater, -89);
        Part(planet.transform, circ, -0.3f, -1.1f, 0.5f, 0.5f, crater, -89);
        Part(planet.transform, circ, 1.0f, 0.9f, 0.35f, 0.35f, crater, -89);
        scrollers.Add(new Scroller { t = planet.transform, factor = 0.03f, wrap = halfW * 2f + 14f });

        // far station modules with solar panels
        int mn = 6;
        float ms = (halfW * 2f + 12f) / mn;
        for (int i = 0; i < mn; i++)
        {
            var go = new GameObject("Module");
            go.transform.SetParent(root, false);
            go.transform.position = new Vector3(-halfW - 6f + i * ms, Random.Range(0.5f, 4.2f), 0);
            float w = Random.Range(1.0f, 1.6f), h = Random.Range(0.5f, 0.8f);
            Color hull = new Color(0.16f, 0.2f, 0.3f), panel = new Color(0.12f, 0.25f, 0.5f);
            Part(go.transform, sqr, 0, 0, w + 2.2f, 0.08f, hull, -80);
            Part(go.transform, sqr, 0, 0, w, h, hull, -80);
            for (int k = -1; k <= 1; k++) Part(go.transform, sqr, k * w * 0.28f, 0.05f, 0.12f, 0.12f, new Color(0.4f, 0.9f, 1f, 0.9f), -79);
            Part(go.transform, sqr, -(w / 2f + 0.55f), 0, 0.7f, 0.5f, panel, -80);
            Part(go.transform, sqr, (w / 2f + 0.55f), 0, 0.7f, 0.5f, panel, -80);
            Part(go.transform, sqr, -(w / 2f + 0.55f), 0, 0.05f, 0.5f, new Color(0.4f, 0.55f, 0.8f), -79);
            Part(go.transform, sqr, (w / 2f + 0.55f), 0, 0.05f, 0.5f, new Color(0.4f, 0.55f, 0.8f), -79);
            scrollers.Add(new Scroller { t = go.transform, factor = 0.1f, wrap = mn * ms });
        }

        // spinning satellites
        int sn = 5;
        float ss = (halfW * 2f + 14f) / sn;
        for (int i = 0; i < sn; i++)
        {
            var go = new GameObject("Satellite");
            go.transform.SetParent(root, false);
            go.transform.position = new Vector3(-halfW - 7f + i * ss, Random.Range(-1.5f, 4f), 0);
            var spin = new GameObject("Spin");
            spin.transform.SetParent(go.transform, false);
            Color sc = new Color(0.2f, 0.32f, 0.55f, 0.85f);
            for (int k = 0; k < 4; k++)
            {
                float a = k * 90f, rad = a * Mathf.Deg2Rad;
                Part(spin.transform, sqr, Mathf.Cos(rad) * 0.85f, Mathf.Sin(rad) * 0.85f, 0.9f, 0.4f, sc, -70, a);
            }
            Part(spin.transform, circ, 0, 0, 0.5f, 0.5f, new Color(0.55f, 0.6f, 0.7f), -69);
            Part(spin.transform, circ, 0, 0, 0.18f, 0.18f, new Color(0.3f, 1f, 1f), -68);
            spinners.Add(new Spinner { t = spin.transform, speed = Random.Range(15f, 30f) * (i % 2 == 0 ? 1f : -1f) });
            scrollers.Add(new Scroller { t = go.transform, factor = 0.2f, wrap = sn * ss });
        }

        // station deck (drawn above the struts so moving struts hide behind it)
        Part(root, sqr, 0, -4.9f, W, 2.2f, new Color(0.14f, 0.16f, 0.24f), 6);
        Part(root, sqr, 0, -3.9f, W, 0.2f, new Color(0.26f, 0.3f, 0.4f), 7);
        int dn = Mathf.CeilToInt((halfW * 2f + 6f) / 0.9f);
        for (int i = 0; i < dn; i++)
        {
            var go = new GameObject("Light");
            go.transform.SetParent(root, false);
            go.transform.position = new Vector3(-halfW - 3f + i * 0.9f, -3.9f, 0);
            Color lc = i % 2 == 0 ? new Color(0.3f, 0.95f, 1f) : new Color(1f, 0.6f, 0.2f);
            Part(go.transform, sqr, 0, 0, 0.3f, 0.1f, lc, 8);
            Part(go.transform, sqr, 0, -0.55f, 0.04f, 0.9f, new Color(0.08f, 0.1f, 0.16f), 8);
            scrollers.Add(new Scroller { t = go.transform, factor = 1f, wrap = dn * 0.9f });
        }

        // mini robots in helmets walking the deck
        int rn = 8;
        float rs = (halfW * 2f + 10f) / rn;
        Color[] pal = { new Color(0.95f, 0.45f, 0.35f), new Color(0.4f, 0.85f, 0.5f), new Color(0.95f, 0.8f, 0.25f), new Color(0.7f, 0.5f, 0.95f), new Color(0.4f, 0.7f, 1f) };
        for (int i = 0; i < rn; i++)
        {
            var go = new GameObject("MiniBot");
            go.transform.SetParent(root, false);
            go.transform.position = new Vector3(-halfW - 5f + i * rs + Random.Range(-0.6f, 0.6f), GroundTop, 0);
            var body = new GameObject("Body");
            body.transform.SetParent(go.transform, false);
            body.transform.localPosition = new Vector3(0, 0.22f, 0);
            Color c = pal[Random.Range(0, pal.Length)];
            Color gray = new Color(0.65f, 0.67f, 0.74f);
            Part(body.transform, sqr, -0.07f, -0.1f, 0.05f, 0.14f, gray, 9);
            Part(body.transform, sqr, 0.07f, -0.1f, 0.05f, 0.14f, gray, 9);
            Part(body.transform, sqr, 0, 0.06f, 0.26f, 0.22f, c, 9);
            Part(body.transform, sqr, 0, 0.27f, 0.22f, 0.18f, Color.Lerp(c, Color.white, 0.35f), 9);
            Part(body.transform, circ, 0.04f, 0.27f, 0.07f, 0.07f, new Color(0.1f, 0.9f, 1f), 10);
            Part(body.transform, circ, 0, 0.28f, 0.32f, 0.32f, new Color(0.7f, 0.9f, 1f, 0.3f), 11);
            Part(body.transform, sqr, 0, 0.44f, 0.02f, 0.1f, gray, 9);
            Part(body.transform, circ, 0, 0.5f, 0.05f, 0.05f, new Color(1f, 0.3f, 0.3f), 10);
            walkers.Add(body.transform);
            scrollers.Add(new Scroller { t = go.transform, factor = 1f, wrap = rn * rs });
        }
    }

    // ------------------------------------------------------------------ player: boxy retro bot
    void BuildPlayer()
    {
        var go = new GameObject("TinyBot");
        go.transform.SetParent(worldRoot.transform, false);
        playerRoot = go.transform;
        playerRoot.position = new Vector3(px, py, 0);
        Transform r = playerRoot;

        Color silver = new Color(0.78f, 0.82f, 0.88f), mid = new Color(0.62f, 0.66f, 0.72f);
        Color gray = new Color(0.5f, 0.54f, 0.6f), red = new Color(0.85f, 0.22f, 0.22f);
        Color orange = new Color(1f, 0.6f, 0.15f), screen = new Color(0.03f, 0.1f, 0.08f);
        Color glow = new Color(0.3f, 1f, 0.6f);

        flameSR = Part(r, tri, 0, -0.52f, 0.22f, 0.3f, new Color(1f, 0.6f, 0.1f), PO - 1, 180f);
        flame = flameSR.transform;
        // legs and boots
        Part(r, sqr, -0.12f, -0.34f, 0.1f, 0.1f, gray, PO);
        Part(r, sqr, 0.12f, -0.34f, 0.1f, 0.1f, gray, PO);
        Part(r, sqr, -0.12f, -0.4f, 0.17f, 0.07f, red, PO);
        Part(r, sqr, 0.12f, -0.4f, 0.17f, 0.07f, red, PO);
        // arms and hands
        Part(r, sqr, -0.3f, -0.1f, 0.09f, 0.22f, gray, PO);
        Part(r, sqr, 0.3f, -0.1f, 0.09f, 0.22f, gray, PO);
        Part(r, sqr, -0.3f, -0.25f, 0.12f, 0.1f, red, PO);
        Part(r, sqr, 0.3f, -0.25f, 0.12f, 0.1f, red, PO);
        // body block, chest buttons, belt
        Part(r, sqr, 0, -0.12f, 0.42f, 0.3f, mid, PO + 1);
        Part(r, sqr, -0.1f, -0.1f, 0.06f, 0.06f, red, PO + 2);
        Part(r, sqr, 0f, -0.1f, 0.06f, 0.06f, new Color(1f, 0.9f, 0.2f), PO + 2);
        Part(r, sqr, 0.1f, -0.1f, 0.06f, 0.06f, glow, PO + 2);
        Part(r, sqr, 0, -0.24f, 0.42f, 0.05f, orange, PO + 2);
        // head block, ears, screen face
        Part(r, sqr, 0, 0.2f, 0.5f, 0.38f, silver, PO + 1);
        Part(r, sqr, -0.29f, 0.2f, 0.06f, 0.14f, gray, PO);
        Part(r, sqr, 0.29f, 0.2f, 0.06f, 0.14f, gray, PO);
        Part(r, sqr, 0, 0.2f, 0.38f, 0.24f, screen, PO + 2);
        eyeL = Part(r, sqr, -0.09f, 0.24f, 0.08f, 0.08f, glow, PO + 3).transform;
        eyeR = Part(r, sqr, 0.09f, 0.24f, 0.08f, 0.08f, glow, PO + 3).transform;
        Part(r, sqr, 0, 0.13f, 0.2f, 0.03f, glow, PO + 3);
        // antenna
        Part(r, sqr, 0, 0.45f, 0.03f, 0.12f, gray, PO);
        antBall = Part(r, circ, 0, 0.55f, 0.09f, 0.09f, new Color(1f, 0.9f, 0.2f), PO + 1).transform;

        // shield bubble
        shieldGO = new GameObject("Shield");
        shieldGO.transform.SetParent(r, false);
        Part(shieldGO.transform, circ, 0, 0.05f, 1.25f, 1.25f, new Color(0.3f, 0.9f, 1f, 0.28f), PO + 6);
        Part(shieldGO.transform, circ, 0, 0.05f, 1.1f, 1.1f, new Color(0.5f, 1f, 1f, 0.12f), PO + 6);
        Part(shieldGO.transform, circ, -0.3f, 0.4f, 0.15f, 0.15f, new Color(1f, 1f, 1f, 0.6f), PO + 7);
        shieldGO.SetActive(false);
    }

    // ------------------------------------------------------------------ struts, hazards, pickups
    void SpawnPipe()
    {
        float gapH = Mathf.Max(minGap, startGap - 0.04f * score);
        bool moving = movingObstacles && score >= 5 && Random.value < 0.35f;
        float amp = moving ? 0.9f : 0f;
        float min = GroundTop + 0.8f + gapH / 2f + amp, max = 4.2f - gapH / 2f - amp;
        float gapY = Mathf.Clamp(lastGapY + Random.Range(-2.6f, 2.6f), min, max);
        lastGapY = gapY;

        var go = new GameObject("Strut");
        go.transform.SetParent(worldRoot.transform, false);
        go.transform.position = new Vector3(viewW + 1.5f, 0, 0);
        var p = new Pipe { t = go.transform, baseGapY = gapY, gapY = gapY, gapH = gapH, amp = amp, moving = moving };
        p.freq = Random.Range(1.6f, 2.4f); p.phase = Random.value * 6.28f;

        var top = new GameObject("Top"); top.transform.SetParent(go.transform, false);
        var bot = new GameObject("Bot"); bot.transform.SetParent(go.transform, false);
        p.topT = top.transform; p.botT = bot.transform;
        BuildPiston(p.topT, gapY + gapH / 2f, true);
        BuildPiston(p.botT, gapY - gapH / 2f, false);

        // spinning satellite blade between this strut and the next
        if (movingObstacles && score >= 10 && Random.value < 0.25f)
        {
            p.hasHaz = true;
            p.hazX = pipeSpacing * 0.5f;
            float hy = Mathf.Clamp(gapY + Random.Range(-1.5f, 1.5f), -1.8f, 3.2f);
            var hub = new GameObject("Blade");
            hub.transform.SetParent(go.transform, false);
            hub.transform.localPosition = new Vector3(p.hazX, hy, 0);
            var bar = new GameObject("Bar");
            bar.transform.SetParent(hub.transform, false);
            bar.transform.localRotation = Quaternion.Euler(0, 0, Random.Range(0f, 180f));
            Part(bar.transform, sqr, 0, 0, 1.6f, 0.14f, new Color(0.95f, 0.95f, 1f), 3);
            Part(bar.transform, sqr, -0.4f, 0, 0.25f, 0.15f, new Color(0.9f, 0.2f, 0.2f), 4);
            Part(bar.transform, sqr, 0.4f, 0, 0.25f, 0.15f, new Color(0.9f, 0.2f, 0.2f), 4);
            Part(bar.transform, circ, -0.8f, 0, 0.2f, 0.2f, new Color(1f, 0.85f, 0.2f), 4);
            Part(bar.transform, circ, 0.8f, 0, 0.2f, 0.2f, new Color(1f, 0.85f, 0.2f), 4);
            Part(hub.transform, circ, 0, 0, 0.32f, 0.32f, new Color(0.4f, 0.45f, 0.55f), 5);
            Part(hub.transform, circ, 0, 0, 0.12f, 0.12f, new Color(1f, 0.3f, 0.3f), 6);
            p.hazHub = hub.transform; p.hazBar = bar.transform;
        }

        // pickup in the gap: bolt (50%), or a power-up (20% once score >= 3)
        int type = Random.value < 0.5f ? 1 : 0;
        if (powerUps && score >= 3 && Random.value < 0.2f) type = Random.value < 0.5f ? 2 : 3;
        if (type != 0)
        {
            var b = new GameObject("Pickup");
            b.transform.SetParent(go.transform, false);
            b.transform.localPosition = new Vector3(0, gapY, 0);
            if (type == 1)
            {
                Color g = new Color(1f, 0.82f, 0.15f);
                Part(b.transform, circ, 0, 0, 0.38f, 0.38f, g, 5);
                Part(b.transform, circ, 0, 0, 0.16f, 0.16f, new Color(0.35f, 0.25f, 0.05f), 6);
                for (int k = 0; k < 3; k++) Part(b.transform, sqr, 0, 0, 0.42f, 0.09f, g, 5, k * 60f);
            }
            else if (type == 2)
            {
                Part(b.transform, circ, 0, 0, 0.46f, 0.46f, new Color(0.2f, 0.8f, 1f), 5);
                Part(b.transform, circ, 0, 0, 0.32f, 0.32f, new Color(0.05f, 0.15f, 0.3f), 6);
                Part(b.transform, circ, 0, 0, 0.14f, 0.14f, Color.white, 7);
            }
            else
            {
                Part(b.transform, circ, 0, 0, 0.46f, 0.46f, new Color(0.7f, 0.45f, 1f), 5);
                Part(b.transform, circ, 0, 0, 0.36f, 0.36f, new Color(0.25f, 0.12f, 0.4f), 6);
                Part(b.transform, sqr, 0, 0.06f, 0.04f, 0.16f, Color.white, 7);
                Part(b.transform, sqr, 0.05f, 0f, 0.12f, 0.04f, Color.white, 7);
            }
            p.pick = b.transform; p.pickType = type;
        }
        pipes.Add(p);
    }

    void BuildPiston(Transform root, float edgeY, bool fromTop)
    {
        float len = fromTop ? 12f : 14f;
        float dir = fromTop ? 1f : -1f;
        float cy = edgeY + dir * len / 2f;
        Color steel = new Color(0.70f, 0.74f, 0.80f), light = new Color(0.92f, 0.95f, 1f), dark = new Color(0.42f, 0.48f, 0.58f);

        Part(root, sqr, 0, cy, 0.8f, len, steel, 1);
        Part(root, sqr, -0.24f, cy, 0.14f, len, light, 2);
        Part(root, sqr, 0.3f, cy, 0.1f, len, dark, 2);
        Part(root, sqr, 0, cy, 0.04f, len, new Color(0.2f, 0.9f, 1f, 0.9f), 2);
        for (float d = 0.9f; d < len - 0.1f; d += 0.9f) Part(root, sqr, 0, edgeY + dir * d, 0.8f, 0.05f, dark, 2);

        float capY = edgeY + dir * 0.21f;
        Part(root, sqr, 0, capY, 1.1f, 0.42f, new Color(0.3f, 0.36f, 0.5f), 3);
        Part(root, sqr, 0, capY - dir * 0.14f, 1.1f, 0.06f, new Color(0.2f, 0.9f, 1f), 4);
        Part(root, circ, -0.4f, capY + dir * 0.04f, 0.1f, 0.1f, new Color(0.85f, 0.9f, 1f), 4);
        Part(root, circ, 0.4f, capY + dir * 0.04f, 0.1f, 0.1f, new Color(0.85f, 0.9f, 1f), 4);
    }

    static bool CircleRect(float cx, float cy, float r, float x0, float x1, float y0, float y1)
    {
        float nx = Mathf.Clamp(cx, x0, x1), ny = Mathf.Clamp(cy, y0, y1);
        float dx = cx - nx, dy = cy - ny;
        return dx * dx + dy * dy < r * r;
    }

    static float DistToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude);
        return (p - (a + ab * t)).magnitude;
    }

    // ------------------------------------------------------------------ game loop
    void ScrollWorld(float dt, float sp)
    {
        foreach (var s in scrollers)
        {
            s.t.position += Vector3.left * sp * s.factor * dt;
            if (s.t.position.x < -halfW - 5f) s.t.position += Vector3.right * s.wrap;
        }
    }

    bool TryShield()
    {
        if (invuln > 0f) return true;
        if (shield)
        {
            shield = false; invuln = 1.2f; shake = 0.25f;
            Sfx(clipBreak);
            return true;
        }
        return false;
    }

    // ---- medals: bronze 10, silver 25, gold 50
    int MedalFor(int s) { return s >= 50 ? 3 : (s >= 25 ? 2 : (s >= 10 ? 1 : 0)); }
    string MedalName(int m) { return m == 3 ? "GOLD" : (m == 2 ? "SILVER" : (m == 1 ? "BRONZE" : "")); }
    Color MedalColor(int m) { return m == 3 ? new Color(1f, 0.82f, 0.2f) : (m == 2 ? new Color(0.8f, 0.85f, 0.92f) : new Color(0.85f, 0.55f, 0.25f)); }

    void AddScore(int n)
    {
        int before = MedalFor(score);
        score += n;
        int after = MedalFor(score);
        if (after > before) { toastMedal = after; toastTimer = 2.5f; Sfx(clipMedal); }
    }

    void DrawMedal(Rect r, int m)
    {
        if (m <= 0) return;
        Color c = MedalColor(m), old = GUI.color;
        float rw = r.width * 0.28f;
        GUI.color = new Color(0.85f, 0.2f, 0.2f);
        GUI.DrawTexture(new Rect(r.x + r.width * 0.2f, r.y - r.height * 0.3f, rw, r.height * 0.6f), Texture2D.whiteTexture);
        GUI.color = new Color(0.2f, 0.4f, 0.9f);
        GUI.DrawTexture(new Rect(r.x + r.width * 0.52f, r.y - r.height * 0.3f, rw, r.height * 0.6f), Texture2D.whiteTexture);
        GUI.color = Color.Lerp(c, Color.black, 0.35f);
        GUI.DrawTexture(r, circ.texture);
        GUI.color = c;
        GUI.DrawTexture(new Rect(r.x + r.width * 0.1f, r.y + r.height * 0.1f, r.width * 0.8f, r.height * 0.8f), circ.texture);
        GUI.color = Color.Lerp(c, Color.white, 0.55f);
        GUI.DrawTexture(new Rect(r.x + r.width * 0.3f, r.y + r.height * 0.3f, r.width * 0.4f, r.height * 0.4f), circ.texture);
        GUI.color = old;
    }

    void Die()
    {
        state = State.Dead;
        deadTimer = 0f;
        vel = 4f;
        shake = 0.3f;
        shield = false; invuln = 0f; slowTimer = 0f;
        Sfx(clipHit);
        newBest = score > best;
        if (score > best)
        {
            best = score;
            PlayerPrefs.SetInt("TBF_best", best);
            PlayerPrefs.Save();
        }
    }

    void Update()
    {
        float rdt = Time.deltaTime;
        if (!Mathf.Approximately(cam.aspect, lastAspect))   // screen rotated, resized or fullscreen toggled
        {
            lastAspect = cam.aspect;
            viewW = halfH * cam.aspect;
            px = -viewW * 0.35f;
        }
        if (Input.GetKeyDown(KeyCode.M)) { muted = !muted; AudioListener.volume = muted ? 0f : 1f; SaveSettings(); }

        bool key = Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.UpArrow) || Input.GetKeyDown(KeyCode.W);
        bool enter = key || Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter);
        bool flap = key || (Input.GetMouseButtonDown(0) && state == State.Playing);

        if (state == State.Settings)
        {
            if (Input.GetKeyDown(KeyCode.Escape)) state = settingsReturn;
            ApplyMusic();
            return;
        }

        if ((state == State.Playing || state == State.Paused || state == State.Dead) && Input.GetKeyDown(KeyCode.R)) { StartGame(false); return; }
        if ((Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(KeyCode.P)) && (state == State.Playing || state == State.Paused))
            state = state == State.Playing ? State.Paused : State.Playing;

        ApplyMusic();
        if (state == State.Paused) return;

        float sdt = rdt * (slowTimer > 0f ? 0.55f : 1f); // gameplay time (slow-mo aware)

        if (state == State.Title)
        {
            py = 0.5f + Mathf.Sin(Time.time * 3f) * 0.25f;
            ScrollWorld(rdt, 1.6f);
            if (enter) { Sfx(clipClick); BeginPlay(); }
        }
        else if (state == State.Playing)
        {
            slowTimer = Mathf.Max(0f, slowTimer - rdt);
            invuln = Mathf.Max(0f, invuln - rdt);
            toastTimer = Mathf.Max(0f, toastTimer - rdt);

            if (flap) { vel = flapSpeed; flameTimer = 0.2f; Sfx(clipFlap); }
            vel = Mathf.Max(vel - gravity * sdt, -13f);
            py += vel * sdt;
            if (py > Ceil) { py = Ceil; vel = Mathf.Min(vel, 0f); }
            if (py - R <= GroundTop)
            {
                py = GroundTop + R;
                if (TryShield()) vel = flapSpeed; else Die();
            }

            scroll = Mathf.Min(startScroll + 0.08f * score, maxScroll);
            if (state == State.Playing) UpdatePipes(sdt);
            ScrollWorld(sdt, scroll);
        }
        else if (state == State.Dead)
        {
            vel -= gravity * rdt;
            py += vel * rdt;
            if (py <= GroundTop + R) { py = GroundTop + R; vel = 0f; }
            deadTimer += rdt;
            if (deadTimer > 0.7f && enter) { StartGame(false); return; }
        }

        AnimatePlayer(rdt);
        foreach (var s in spinners) s.t.Rotate(0, 0, s.speed * sdt);
        for (int i = 0; i < walkers.Count; i++)
            walkers[i].localPosition = new Vector3(0, 0.22f + Mathf.Abs(Mathf.Sin(Time.time * 8f + i)) * 0.04f, 0);
        for (int i = 0; i < stars.Count; i++)
            stars[i].color = new Color(1f, 1f, 1f, 0.35f + 0.65f * (0.5f + 0.5f * Mathf.Sin(Time.time * 2f + starPh[i])));

        if (shake > 0f)
        {
            shake -= rdt;
            Vector2 o = Random.insideUnitCircle * shake * 0.4f;
            cam.transform.position = new Vector3(o.x, o.y, -10);
        }
        else cam.transform.position = new Vector3(0, 0, -10);
    }

    void UpdatePipes(float dt)
    {
        if (pipes.Count == 0 || pipes[pipes.Count - 1].t.position.x < viewW + 1.5f - pipeSpacing) SpawnPipe();

        for (int i = pipes.Count - 1; i >= 0; i--)
        {
            var p = pipes[i];
            p.t.position += Vector3.left * scroll * dt;
            float x = p.t.position.x;

            // moving struts
            p.age += dt;
            float dy = p.moving ? p.amp * Mathf.Sin(p.age * p.freq + p.phase) : 0f;
            p.gapY = p.baseGapY + dy;
            if (p.moving)
            {
                p.topT.localPosition = new Vector3(0, dy, 0);
                p.botT.localPosition = new Vector3(0, dy, 0);
            }
            if (p.pick != null && !p.taken)
            {
                p.pick.localPosition = new Vector3(0, p.gapY, 0);
                if (p.pickType == 1) p.pick.Rotate(0, 0, 180f * dt);
            }
            if (p.hasHaz) p.hazBar.Rotate(0, 0, 150f * dt);

            if (!p.scored && x < px) { p.scored = true; AddScore(1); Sfx(clipScore); }

            // pickups
            if (p.pick != null && !p.taken)
            {
                float ddx = x - px, ddy = p.gapY - py;
                if (ddx * ddx + ddy * ddy < 0.5f * 0.5f)
                {
                    p.taken = true;
                    p.pick.gameObject.SetActive(false);
                    if (p.pickType == 1) { bolts++; AddScore(1); Sfx(clipBolt); }
                    else if (p.pickType == 2) { shield = true; Sfx(clipPower); }
                    else { slowTimer = 5f; Sfx(clipPower); }
                }
            }

            // collisions
            bool hit = CircleRect(px, py, R, x - 0.5f, x + 0.5f, p.gapY + p.gapH / 2f, 20f)
                    || CircleRect(px, py, R, x - 0.5f, x + 0.5f, -20f, p.gapY - p.gapH / 2f);
            if (!hit && p.hasHaz)
            {
                Vector2 c = p.hazHub.position;
                float a = p.hazBar.eulerAngles.z * Mathf.Deg2Rad;
                Vector2 d = new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * 0.8f;
                if (DistToSegment(new Vector2(px, py), c - d, c + d) < R + 0.07f) hit = true;
            }
            if (hit && !TryShield()) { Die(); return; }

            if (x < -viewW - 4f) { Destroy(p.t.gameObject); pipes.RemoveAt(i); }
        }
    }

    void AnimatePlayer(float dt)
    {
        playerRoot.position = new Vector3(px, py, 0);
        float tilt = state == State.Dead ? -70f : Mathf.Clamp(vel * 3f, -30f, 25f);
        playerRoot.rotation = Quaternion.Euler(0, 0, tilt);
        antBall.localPosition = new Vector3(Mathf.Sin(Time.time * 10f) * 0.02f, 0.55f, 0);

        flameTimer -= dt;
        bool on = (flameTimer > 0f || state == State.Title) && state != State.Dead;
        flameSR.enabled = on;
        if (on) flame.localScale = new Vector3(0.22f, 0.26f + Random.value * 0.15f, 1f);

        Color eye = state == State.Dead ? new Color(1f, 0.25f, 0.25f) : new Color(0.3f, 1f, 0.6f);
        eyeL.GetComponent<SpriteRenderer>().color = eye;
        eyeR.GetComponent<SpriteRenderer>().color = eye;

        bool shieldVisible = shield || (invuln > 0f && Mathf.FloorToInt(Time.time * 12f) % 2 == 0);
        shieldGO.SetActive(shieldVisible && state != State.Dead);
    }

    // ------------------------------------------------------------------ UI
    void EnsureStyles()
    {
        if (labelStyle != null) return;
        labelStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, wordWrap = false, clipping = TextClipping.Overflow };
        buttonStyle = new GUIStyle(GUI.skin.button) { fontStyle = FontStyle.Bold, wordWrap = false };
        sliderStyle = new GUIStyle(GUI.skin.horizontalSlider);
        thumbStyle = new GUIStyle(GUI.skin.horizontalSliderThumb);
    }

    void ShadowLabel(Rect r, string text, Color col, TextAnchor a = TextAnchor.MiddleCenter)
    {
        labelStyle.alignment = a;
        labelStyle.normal.textColor = new Color(0, 0, 0, 0.6f);
        GUI.Label(new Rect(r.x + 3, r.y + 3, r.width, r.height), text, labelStyle);
        labelStyle.normal.textColor = col;
        GUI.Label(r, text, labelStyle);
        labelStyle.alignment = TextAnchor.MiddleCenter;
    }

    bool Btn(Rect r, string text)
    {
        if (GUI.Button(r, text, buttonStyle)) { Sfx(clipClick); return true; }
        return false;
    }

    void Dim(float a, Rect? area = null)
    {
        Color old = GUI.color;
        GUI.color = new Color(0, 0, 0, a);
        GUI.DrawTexture(area ?? new Rect(0, 0, Screen.width, Screen.height), Texture2D.whiteTexture);
        GUI.color = old;
    }

    void OpenSettings(State from)
    {
        settingsReturn = from;
        state = State.Settings;
    }

    void OnGUI()
    {
        if (circ == null) return;
        EnsureStyles();
        float W = Screen.width, H = Screen.height;
        // Layout unit: equals the screen height on a normal landscape screen and
        // shrinks to fit the width when the screen is narrow (phone held upright).
        float U = Mathf.Min(H, W * 0.8f);
        float cy = H * 0.5f;
        Color cyan = new Color(0.3f, 1f, 1f), gold = new Color(1f, 0.85f, 0.25f), red = new Color(1f, 0.4f, 0.4f);
        buttonStyle.fontSize = Mathf.RoundToInt(U * 0.045f);
        float bw = U * 0.7f, bh = U * 0.11f, bx = W / 2f - bw / 2f;

        // ---- HUD (hidden on the game-over screen, which shows the results itself)
        if (state == State.Playing || state == State.Paused)
        {
            if (slowTimer > 0f)
            {
                Color old = GUI.color;
                GUI.color = new Color(0.5f, 0.3f, 1f, 0.14f);
                GUI.DrawTexture(new Rect(0, 0, W, H), Texture2D.whiteTexture);
                GUI.color = old;
            }
            labelStyle.fontSize = Mathf.RoundToInt(U * 0.12f);
            ShadowLabel(new Rect(0, H * 0.04f, W, U * 0.16f), score.ToString(), Color.white);
            labelStyle.fontSize = Mathf.RoundToInt(U * 0.04f);
            ShadowLabel(new Rect(20f, 16f, W * 0.5f, U * 0.07f), "Bolts: " + bolts, gold, TextAnchor.MiddleLeft);
            float yy = 16f + U * 0.065f;
            if (shield) { ShadowLabel(new Rect(20f, yy, W * 0.5f, U * 0.06f), "SHIELD READY", cyan, TextAnchor.MiddleLeft); yy += U * 0.055f; }
            if (slowTimer > 0f) ShadowLabel(new Rect(20f, yy, W * 0.5f, U * 0.06f), "SLOW-MO " + slowTimer.ToString("0.0") + "s", new Color(0.8f, 0.6f, 1f), TextAnchor.MiddleLeft);

            if (toastTimer > 0f && state == State.Playing)
            {
                labelStyle.fontSize = Mathf.RoundToInt(U * 0.07f);
                ShadowLabel(new Rect(0, H * 0.22f, W, U * 0.1f), MedalName(toastMedal) + " MEDAL!", MedalColor(toastMedal));
                DrawMedal(new Rect(W / 2f - U * 0.04f, H * 0.22f + U * 0.12f, U * 0.08f, U * 0.08f), toastMedal);
            }
        }

        // ---- title screen
        if (state == State.Title)
        {
            float top = cy - U * 0.42f;
            Dim(0.25f);
            labelStyle.fontSize = Mathf.RoundToInt(U * 0.11f);
            ShadowLabel(new Rect(0, top + U * 0.03f, W, U * 0.16f), "TINY BOT FLAP", cyan);
            labelStyle.fontSize = Mathf.RoundToInt(U * 0.045f);
            ShadowLabel(new Rect(0, top + U * 0.20f, W, U * 0.08f), "Fly the little retro robot home", Color.white);
            if (Btn(new Rect(bx, top + U * 0.40f, bw, bh), "START")) BeginPlay();
            if (state == State.Title && Btn(new Rect(bx, top + U * 0.54f, bw, bh), "SETTINGS")) OpenSettings(State.Title);
            labelStyle.fontSize = Mathf.RoundToInt(U * 0.04f);
            ShadowLabel(new Rect(0, top + U * 0.70f, W, U * 0.07f),
                "Best: " + best + (MedalFor(best) > 0 ? " (" + MedalName(MedalFor(best)) + ")" : ""), gold);
            labelStyle.fontSize = Mathf.RoundToInt(U * 0.03f);
            ShadowLabel(new Rect(0, top + U * 0.78f, W, U * 0.06f), "Tap / click / SPACE = thrust     P = pause     M = sound", Color.white);
        }

        // ---- settings
        if (state == State.Settings)
        {
            Dim(0.75f);
            sliderStyle.fixedHeight = U * 0.025f;
            thumbStyle.fixedHeight = U * 0.04f; thumbStyle.fixedWidth = U * 0.04f;
            float top = cy - U * 0.43f, rh = U * 0.1f;
            labelStyle.fontSize = Mathf.RoundToInt(U * 0.09f);
            ShadowLabel(new Rect(0, top, W, U * 0.13f), "SETTINGS", gold);

            float rw = Mathf.Min(W * 0.92f, U * 1.1f), rx = (W - rw) / 2f, y = top + U * 0.15f;
            labelStyle.fontSize = Mathf.RoundToInt(U * 0.045f);
            ShadowLabel(new Rect(rx, y, rw * 0.35f, rh), "Music", Color.white, TextAnchor.MiddleLeft);
            float nm = GUI.HorizontalSlider(new Rect(rx + rw * 0.4f, y + rh * 0.3f, rw * 0.6f, rh * 0.4f), musicVol, 0f, 1f, sliderStyle, thumbStyle);
            if (!Mathf.Approximately(nm, musicVol)) { musicVol = nm; SaveSettings(); }
            y += rh;
            ShadowLabel(new Rect(rx, y, rw * 0.35f, rh), "Effects", Color.white, TextAnchor.MiddleLeft);
            float ns = GUI.HorizontalSlider(new Rect(rx + rw * 0.4f, y + rh * 0.3f, rw * 0.6f, rh * 0.4f), sfxVol, 0f, 1f, sliderStyle, thumbStyle);
            if (!Mathf.Approximately(ns, sfxVol)) { sfxVol = ns; SaveSettings(); }
            y += rh;
            if (Btn(new Rect(rx, y, rw, rh * 0.85f), "Moving obstacles: " + (movingObstacles ? "ON" : "OFF"))) { movingObstacles = !movingObstacles; SaveSettings(); }
            y += rh;
            if (Btn(new Rect(rx, y, rw, rh * 0.85f), "Power-ups: " + (powerUps ? "ON" : "OFF"))) { powerUps = !powerUps; SaveSettings(); }
            y += rh;
            if (Btn(new Rect(rx, y, rw, rh * 0.85f), "Sound: " + (muted ? "OFF" : "ON"))) { muted = !muted; AudioListener.volume = muted ? 0f : 1f; SaveSettings(); }
            y += rh;
            if (Btn(new Rect(rx, y, rw, rh * 0.85f), "Reset best score (" + best + ")")) { best = 0; PlayerPrefs.SetInt("TBF_best", 0); PlayerPrefs.Save(); }
            y += rh;
            if (Btn(new Rect(bx, y, bw, rh * 0.85f), "BACK")) state = settingsReturn;
        }

        // ---- pause
        if (state == State.Paused)
        {
            Dim(0.55f);
            float top = cy - U * 0.32f;
            labelStyle.fontSize = Mathf.RoundToInt(U * 0.12f);
            ShadowLabel(new Rect(0, top, W, U * 0.16f), "PAUSED", gold);
            if (Btn(new Rect(bx, top + U * 0.22f, bw, bh), "RESUME")) state = State.Playing;
            if (state == State.Paused && Btn(new Rect(bx, top + U * 0.36f, bw, bh), "SETTINGS")) OpenSettings(State.Paused);
            if (state == State.Paused && Btn(new Rect(bx, top + U * 0.50f, bw, bh), "MAIN MENU")) { StartGame(true); return; }
        }

        // ---- game over
        if (state == State.Dead)
        {
            float top = cy - U * 0.41f;
            Dim(0.5f, new Rect(0, top, W, U * 0.82f));
            labelStyle.fontSize = Mathf.RoundToInt(U * 0.10f);
            ShadowLabel(new Rect(0, top + U * 0.02f, W, U * 0.14f), "SYSTEM FAILURE", red);
            labelStyle.fontSize = Mathf.RoundToInt(U * 0.055f);
            ShadowLabel(new Rect(0, top + U * 0.17f, W, U * 0.09f), "Score " + score + "   Best " + best + "   Bolts " + bolts, Color.white);

            int m = MedalFor(score);
            labelStyle.fontSize = Mathf.RoundToInt(U * 0.045f);
            if (m > 0)
            {
                DrawMedal(new Rect(W / 2f - U * 0.04f, top + U * 0.31f, U * 0.08f, U * 0.08f), m);
                ShadowLabel(new Rect(0, top + U * 0.40f, W, U * 0.07f), MedalName(m) + " MEDAL", MedalColor(m));
                if (newBest) ShadowLabel(new Rect(0, top + U * 0.46f, W, U * 0.06f), "NEW BEST!", gold);
            }
            else
            {
                ShadowLabel(new Rect(0, top + U * 0.36f, W, U * 0.07f), "Score 10 for a bronze medal", Color.white);
                if (newBest) ShadowLabel(new Rect(0, top + U * 0.43f, W, U * 0.06f), "NEW BEST!", gold);
            }

            if (deadTimer > 0.7f)
            {
                if (Btn(new Rect(bx, top + U * 0.56f, bw, bh), "PLAY AGAIN")) { StartGame(false); return; }
                if (Btn(new Rect(bx, top + U * 0.68f, bw, bh), "MAIN MENU")) { StartGame(true); return; }
            }
        }
    }
}
