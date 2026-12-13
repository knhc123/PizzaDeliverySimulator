using UnityEngine;
using UnityEngine.SceneManagement;
using System.Reflection;

// Local audio playback; collision notifications are synchronized by PizzaGame.
[DisallowMultipleComponent]
public class PizzaCuteAudio : MonoBehaviour
{
    public static float BgmVolume
    {
        get { return Mathf.Clamp01(PlayerPrefs.GetFloat("Pizza.Bgm",1f)); }
        set { PlayerPrefs.SetFloat("Pizza.Bgm",Mathf.Clamp01(value)); }
    }
    public static float SfxVolume
    {
        get { return Mathf.Clamp01(PlayerPrefs.GetFloat("Pizza.Sfx",1f)); }
        set { PlayerPrefs.SetFloat("Pizza.Sfx",Mathf.Clamp01(value)); }
    }
    AudioSource music, engine, fx;
    AudioClip menuMusic, driveMusic, engineClip, clickClip, deliveryClip, refillClip, upgradeClip, startClip;
    AudioClip collisionClip;
    AudioClip stage2Music, stage3Music;
    FieldInfo stageField, storyField;
    bool generatedCollision;
    Component game;

    public void PlayCollision(float strength)
    {
        Play(collisionClip, Mathf.Lerp(.35f,.95f,Mathf.Clamp01(strength)));
    }

    static AudioClip MakeCollisionClip()
    {
        const int sampleRate = 22050;
        int count = Mathf.RoundToInt(sampleRate * .19f);
        float[] samples = new float[count];
        var rng = new System.Random(370);
        float lowNoise = 0f;
        for (int i=0; i<count; i++)
        {
            float t = (float)i/sampleRate;
            lowNoise = .83f*lowNoise + .17f*(float)(rng.NextDouble()*2.0-1.0);
            float envelope = Mathf.Min(1f,t/.004f)*Mathf.Exp(-t*30f);
            samples[i] = envelope*(.53f*Mathf.Sin(2f*Mathf.PI*(95f*t-140f*t*t)) + .65f*lowNoise);
        }
        var clip = AudioClip.Create("PizzaCollision",count,1,sampleRate,false);
        clip.SetData(samples,0);
        return clip;
    }

    void OnDestroy()
    {
        if (generatedCollision && collisionClip != null) Destroy(collisionClip);
    }

    FieldInfo deliveredField, pizzaField, moneyField, speedField, startedField, pausedField;
    int oldDelivered, oldPizzas, oldMoney;
    bool wasPlaying, initialized;
    float lastClickTime;
    string lastScene = "";

    static AudioSource MakeSource(GameObject host, bool loop, float volume)
    {
        AudioSource a = host.AddComponent<AudioSource>();
        a.playOnAwake = false; a.loop = loop; a.spatialBlend = 0f; a.volume = volume;
        return a;
    }
    void Awake()
    {
        music = MakeSource(gameObject, true, .24f * BgmVolume);
        engine = MakeSource(gameObject, true, 0f);
        fx = MakeSource(gameObject, false, .7f * SfxVolume);
        menuMusic = Resources.Load<AudioClip>("PizzaDelivery/Audio/MenuBGM");
        driveMusic = Resources.Load<AudioClip>("PizzaDelivery/Audio/DriveBGM");
        stage2Music = Resources.Load<AudioClip>("PizzaDelivery/Audio/Stage2BGM");
        stage3Music = Resources.Load<AudioClip>("PizzaDelivery/Audio/Stage3BGM");
        engineClip = Resources.Load<AudioClip>("PizzaDelivery/Audio/EngineLoop");
        clickClip = Resources.Load<AudioClip>("PizzaDelivery/Audio/Click");
        deliveryClip = Resources.Load<AudioClip>("PizzaDelivery/Audio/Delivery");
        refillClip = Resources.Load<AudioClip>("PizzaDelivery/Audio/Refill");
        upgradeClip = Resources.Load<AudioClip>("PizzaDelivery/Audio/Upgrade");
        startClip = Resources.Load<AudioClip>("PizzaDelivery/Audio/Start");
        collisionClip = Resources.Load<AudioClip>("PizzaDelivery/Audio/Collision");
        if (collisionClip == null) { collisionClip = MakeCollisionClip(); generatedCollision = true; }
        engine.clip = engineClip;
        if (engineClip != null) engine.Play();
    }
    void Start()
    {
        // PizzaGame is attached to this object in the existing project.
        var type = System.Type.GetType("PizzaGame");
        if (type == null)
            foreach (var c in GetComponents<MonoBehaviour>())
                if (c.GetType().Name == "PizzaGame") { type = c.GetType(); break; }
        if (type == null) { enabled = false; return; }
        game = GetComponent(type);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        deliveredField = type.GetField("delivered", flags);
        pizzaField = type.GetField("pizzasOnboard", flags);
        moneyField = type.GetField("money", flags);
        speedField = type.GetField("speed", flags);
        startedField = type.GetField("started", flags);
        pausedField = type.GetField("gamePaused", flags);
        stageField = type.GetField("stageNumber", flags);
        storyField = type.GetField("storyPhase", flags);
    }
    int ReadInt(FieldInfo field) { return field != null && game != null ? (int)field.GetValue(game) : 0; }
    bool ReadBool(FieldInfo field) { return field != null && game != null && (bool)field.GetValue(game); }
    float ReadFloat(FieldInfo field) { return field != null && game != null ? (float)field.GetValue(game) : 0f; }
    void Play(AudioClip clip, float volume = 1f)
    {
        if (clip != null && fx != null) { fx.volume = .7f * SfxVolume; fx.PlayOneShot(clip, volume); }
    }
    void Update()
    {
        if (game == null) return;
        string scene = SceneManager.GetActiveScene().name;
        bool inGame = scene == "PizzaCity" && ReadBool(startedField);
        bool paused = ReadBool(pausedField);
        int stage = ReadInt(stageField);
        bool story = ReadInt(storyField) != 0;
        AudioClip next = scene == "MainMenu" ? menuMusic :
            stage == 3 ? (stage3Music != null ? stage3Music : driveMusic) :
            stage == 2 ? (stage2Music != null ? stage2Music : driveMusic) : driveMusic;
        bool changed = scene != lastScene || next != music.clip;
        if (changed)
        {
            lastScene = scene;
            music.Stop();
            music.clip = next;
            music.volume = 0f;
            if (next != null) music.Play();
            initialized = false;
        }
        if (inGame && !wasPlaying) Play(startClip, .75f);
        if (inGame && !initialized)
        {
            oldDelivered = ReadInt(deliveredField);
            oldPizzas = ReadInt(pizzaField);
            oldMoney = ReadInt(moneyField);
            initialized = true;
        }
        if (!inGame) initialized = false;
        if (inGame && initialized)
        {
            int d = ReadInt(deliveredField), p = ReadInt(pizzaField), m = ReadInt(moneyField);
            if (d > oldDelivered) Play(deliveryClip, .95f);
            else if (p > oldPizzas && m >= oldMoney) Play(refillClip, .8f);
            if (m < oldMoney) Play(upgradeClip, .85f);
            oldDelivered = d; oldPizzas = p; oldMoney = m;
        }
        wasPlaying = inGame;
        float speed = Mathf.Abs(ReadFloat(speedField));
        float targetVolume = inGame && !paused && !story ? Mathf.Lerp(.07f,.27f,Mathf.Clamp01(speed/35f)) : 0f;
        fx.volume = .7f * SfxVolume;
        engine.volume = Mathf.MoveTowards(engine.volume,targetVolume * SfxVolume,Time.unscaledDeltaTime*.6f);
        engine.pitch = Mathf.Lerp(engine.pitch, .78f + Mathf.Clamp01(speed/35f)*.72f,Time.unscaledDeltaTime*3f);
        music.volume = Mathf.MoveTowards(music.volume, (paused || story ? .08f : .23f) * BgmVolume,Time.unscaledDeltaTime*.4f);
    }
    void OnGUI()
    {
        // One click sound per pointer press, including menu, lobby and upgrade buttons.
        if (Event.current.type == EventType.MouseDown && Event.current.button == 0 &&
            Time.realtimeSinceStartup - lastClickTime > .08f)
        {
            lastClickTime = Time.realtimeSinceStartup;
            Play(clickClip, .35f);
        }
    }
}
