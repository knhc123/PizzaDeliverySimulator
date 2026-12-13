using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using Unity.Services.Core;
using Unity.Services.Authentication;
using Unity.Services.Relay;
using Unity.Services.Relay.Models;
using Unity.Networking.Transport.Relay;

public class PizzaGame : MonoBehaviour
{
    static PizzaGame instance;
    int collisionSoundSerial;
    float collisionSoundStrength;
    float nextCollisionSound;
    void ReportCollision(float impact)
    {
        if (impact < 1.2f || Time.unscaledTime < nextCollisionSound) return;
        nextCollisionSound = Time.unscaledTime + .45f;
        collisionSoundStrength = Mathf.Clamp01(impact / 12f);
        collisionSoundSerial++;
        GetComponent<PizzaCuteAudio>()?.PlayCollision(collisionSoundStrength);
    }

    Texture2D menuArt;
    int lastSeenDelivered = -1;
    int rewardPopupAmount;
    float rewardPopupTime = -100f;
    const float RewardPopupDuration = 1.3f;
    bool chooseRole;
    bool settingsOpen;
    bool pauseSettingsOpen;
    bool howtoOpen;
    bool exitConfirmOpen;
    bool hostSteers = true;
    bool worldBuilt;
    bool loadingGame;
    const string RoleMessage = "PizzaRole";
    bool hostDisconnected;
    bool clientWasConnected;
    float clientConnectTime;
    float lastServerMessageTime;
    const float ServerSilenceTimeout = 7f;
    const float JoinConnectTimeout = 15f;
    string menuNotice = "";
    Vector3 displayedCarPosition;
    float displayedYaw;
    bool visualInitialized;
    // Render remote movement slightly behind received packets, rather than
    // chasing the newest packet. This absorbs normal Relay packet jitter.
    struct CarSnapshot
    {
        public float receivedAt;
        public Vector3 position;
        public float rotation;
        public float velocity;
    }
    readonly System.Collections.Generic.List<CarSnapshot> carSnapshots =
        new System.Collections.Generic.List<CarSnapshot>(12);
    const float SnapshotPlaybackDelay = .16f;
    const float MaxPredictionTime = .10f;

    NetworkManager net;
    UnityTransport transport;
    GameObject car;
    Transform cameraTarget;
    Vector3 carPosition = new Vector3(0,0.8f,0);
    float yaw, speed, timer = 180;
    int delivered = 0;
    float steer, pedal;
    int role = -1; // host steering, joining client pedals
    string joinCode = "", status = "방을 만들거나 코드를 입력하세요.";
    bool started;
    bool soloTest;
    // Stage 1 tutorial progress is authoritative and shared with the guest.
    int tutorialStep, tutorialExpansionStart;
    int stageNumber = 1, campaignDelivered;
    // Host-authoritative story overlay: 0=driving, 1=introduction, 2=clear.
    int storyPhase;
    bool storyClearShown;
    bool StoryActive => storyPhase != 0;
    void BeginStory()
    {
        storyPhase=1; storyClearShown=false;
        speed=steer=pedal=0f; upgradeOpen=devAutoForward=gamePaused=false;
    }
    void CheckStoryClear()
    {
        if (!LocalAuthority || !started || !worldBuilt || StoryActive || storyClearShown || gamePaused) return;
        bool clear=stageNumber==1 ? tutorialStep==TutorialFinalStep : stageNumber==2 ? Stage2Cleared : Stage3Cleared;
        if (!clear) return;
        storyClearShown=true; storyPhase=2;
        speed=steer=pedal=0f; upgradeOpen=devAutoForward=false;
    }
    void AdvanceStory()
    {
        if (!LocalAuthority) return;
        if (storyPhase==1) { storyPhase=0; steer=pedal=0f; return; }
        if (storyPhase!=2) return;
        if (stageNumber==1) EnterStage2();
        else if (stageNumber==2) EnterStage3();
        else { storyPhase=0; steer=pedal=0f; }
    }

    const int Stage2Goal = 15000;
    const int Stage3Goal = 30000;
    const int MaxOrders = 10;
    bool Stage3Cleared => stageNumber == 3 && cityLevel == 2 && money >= Stage3Goal;
    readonly float[] bridgeLanes = {-80f,-40f,0f,40f,80f};
    const float RiverX = -20f;
    float RoadWidth => stageNumber == 1 ? 8f : stageNumber == 2 ? 10f : 12f;
    const float BridgeWidth = 12f;
    const float BridgeRailOffset = 5.8f;
    const int TrafficCount = 12; // fixed packet size on both peers
    int ActiveTrafficCount => stageNumber == 3 ? 4 + 4 * Mathf.Clamp(cityLevel,0,2) : 0;
    readonly float[] trafficDistance = new float[TrafficCount];
    readonly GameObject[] trafficCars = new GameObject[TrafficCount];
    float TrafficLoopLength(int i) { return 4f * (TrafficX(i)+TrafficZ(i)); }
    float TrafficX(int i) { return i<4?37.5f:i<8?57.5f:97.5f; }
    float TrafficZ(int i) { return i<4?37.5f:i<8?40f:80f; }
    Vector3 TrafficPosition(int i, float distance, out float heading)
    {
        float x=TrafficX(i), z=TrafficZ(i), d=Mathf.Repeat(distance,TrafficLoopLength(i));
        if(d<2*x) { heading=90f; return new Vector3(-x+d,.35f,-z); }
        d-=2*x;
        if(d<2*z) { heading=0f; return new Vector3(x,.35f,-z+d); }
        d-=2*z;
        if(d<2*x) { heading=270f; return new Vector3(x-d,.35f,z); }
        heading=180f; return new Vector3(-x,.35f,z-(d-2*x));
    }
    void BuildTraffic()
    {
        Array.Clear(trafficCars,0,trafficCars.Length);
        if(stageNumber!=3) return;
        Color[] colors={new Color(.24f,.55f,.9f),new Color(.95f,.73f,.22f),new Color(.65f,.38f,.83f),new Color(.3f,.75f,.55f)};
        for(int i=0;i<TrafficCount;i++)
        {
            if(LocalAuthority) trafficDistance[i]=12f+(i%4)*TrafficLoopLength(i)/4f;
            var root=new GameObject("City traffic "+i); trafficCars[i]=root;
            var t=root.transform;
            if(!TryBuildingAsset(t,"Props/NPC_Car_"+(i%4+1),new Vector3(2.45f,1.65f,3.7f)))
            {
                Part("Body",t,new Vector3(0,.45f,0),new Vector3(2.1f,.8f,3.7f),colors[i%4]);
                Part("Cabin",t,new Vector3(0,1.15f,-.2f),new Vector3(1.8f,.8f,1.8f),new Color(.65f,.84f,.91f));
                for(int side=-1;side<=1;side+=2) for(int axle=-1;axle<=1;axle+=2)
                    Part("Wheel",t,new Vector3(side*1.05f,.15f,axle*1.15f),new Vector3(.35f,.65f,.7f),new Color(.12f,.15f,.19f));
            }
        }
        RenderTraffic();
    }
    void RenderTraffic()
    {
        for(int i=0;i<TrafficCount;i++) if(trafficCars[i])
        {
            bool active=i<ActiveTrafficCount;
            trafficCars[i].SetActive(active);
            if(!active) continue;
            float angle; Vector3 pos=TrafficPosition(i,trafficDistance[i],out angle);
            trafficCars[i].transform.SetPositionAndRotation(pos,Quaternion.Euler(0,angle,0));
        }
    }
    float FlatDistance(Vector3 a, Vector3 b) { return new Vector2(a.x-b.x,a.z-b.z).magnitude; }
    void TickTraffic()
    {
        for(int i=0;i<ActiveTrafficCount;i++)
        {
            float angle; float next=Mathf.Repeat(trafficDistance[i]+5.5f*Time.deltaTime,TrafficLoopLength(i));
            Vector3 pos=TrafficPosition(i,next,out angle);
            if(FlatDistance(pos,carPosition)<6.2f) continue;
            bool blocked=false;
            for(int j=0;j<ActiveTrafficCount;j++) if(j!=i)
            {
                float otherAngle; Vector3 other=TrafficPosition(j,trafficDistance[j],out otherAngle);
                if(FlatDistance(pos,other)<5f) { blocked=true; break; }
            }
            if(!blocked) trafficDistance[i]=next;
        }
    }
    bool HitsTraffic(Vector3 p)
    {
        for(int i=0;i<ActiveTrafficCount;i++)
        {
            float a; Vector3 npc=TrafficPosition(i,trafficDistance[i],out a);
            float next=FlatDistance(p,npc);
            if(next<4.4f && next<FlatDistance(carPosition,npc)-.0001f) return true;
        }
        return false;
    }
    // Exact 2D separating-axis test: rotated vehicle vs axis-aligned obstacle.
    const float RailCarHalfWidth = 2.10f, RailCarHalfLength = 3.20f;
    bool CarOverlapsRect(Vector3 p, float angle, float x, float z, float hx, float hz)
    {
        float r = angle * Mathf.Deg2Rad;
        float c = Mathf.Cos(r), sn = Mathf.Sin(r);
        float ac = Mathf.Abs(c), ass = Mathf.Abs(sn);
        float dx = x-p.x, dz = z-p.z;
        float w = RailCarHalfWidth, l = RailCarHalfLength;
        if (Mathf.Abs(dx) >= hx + ac*w + ass*l) return false;
        if (Mathf.Abs(dz) >= hz + ass*w + ac*l) return false;
        if (Mathf.Abs(dx*c-dz*sn) >= w+hx*ac+hz*ass) return false;
        if (Mathf.Abs(dx*sn+dz*c) >= l+hx*ass+hz*ac) return false;
        return true;
    }
    bool HitsRiver(Vector3 p, float angle)
    {
        if (stageNumber != 3 || Mathf.Abs(p.x-RiverX)>12f) return false;
        // Rails match the visible cubes, including their ends.
        foreach (float z in bridgeLanes)
        {
            if (CarOverlapsRect(p,angle,RiverX,z-BridgeRailOffset,7f,.125f) ||
                CarOverlapsRect(p,angle,RiverX,z+BridgeRailOffset,7f,.125f)) return true;
        }
        // Only the exposed water between bridge decks is solid to the car.
        float start = -112f;
        foreach (float z in bridgeLanes)
        {
            float end = z-BridgeWidth*.5f;
            if (end>start && CarOverlapsRect(p,angle,RiverX,(start+end)*.5f,5f,(end-start)*.5f)) return true;
            start = z+BridgeWidth*.5f;
        }
        return start<112f && CarOverlapsRect(p,angle,RiverX,(start+112f)*.5f,5f,(112f-start)*.5f);
    }
    bool HitsRiver(Vector3 p) { return HitsRiver(p,yaw); }
    float RouteDistance(Vector3 a, Vector3 b)
    {
        float direct=Mathf.Abs(a.x-b.x)+Mathf.Abs(a.z-b.z);
        if(stageNumber!=3 || (a.x-RiverX)*(b.x-RiverX)>=0) return direct;
        float best=float.MaxValue;
        foreach(float z in bridgeLanes)
            if(Mathf.Abs(z)<RegionLimit-2f)
                best=Mathf.Min(best,Mathf.Abs(a.x-b.x)+Mathf.Abs(a.z-z)+Mathf.Abs(b.z-z));
        return best;
    }
    void EnterStage3()
    {
        if(!LocalAuthority || !Stage2Cleared) return;
        stageNumber=3;
        campaignDelivered+=delivered;
        delivered=0; money=300; engineLevel=capacityLevel=cityLevel=handlingLevel=0;
        pizzasOnboard=3; carPosition=new Vector3(0,.8f,0);
        yaw=speed=steer=pedal=0f; upgradeOpen=gamePaused=devAutoForward=false;
        lastDeliveredHouse=-1; BeginOrderBatch(); BeginStory();
        status="대도시 진출! 다리를 이용해 강 건너 주문을 배달하세요.";
        ReloadCity();
    }
    bool Stage2Cleared => stageNumber == 2 && cityLevel == 2 && money >= Stage2Goal;
    // Road closures are deterministic on both peers. x,z are segment midpoints.
    readonly Vector3[] stage2Closures = { new Vector3(20,0,10), new Vector3(-10,0,20),
        new Vector3(-40,0,-30), new Vector3(50,0,-20), new Vector3(60,0,50), new Vector3(-70,0,-60) };
    bool ClosureVertical(Vector3 c) => Mathf.Abs(c.x % 20f) < .01f;
    bool HitsClosure(Vector3 p)
    {
        if(stageNumber != 2) return false;
        foreach(var c in stage2Closures)
        {
            bool v=ClosureVertical(c);
            if(Mathf.Abs(p.x-c.x)<(v?13.5f:2.3f) && Mathf.Abs(p.z-c.z)<(v?2.3f:13.5f)) return true;
        }
        return false;
    }
    void ReloadCity()
    {
        ClearCameraOccluders();
        worldBuilt=false; visualInitialized=false; carSnapshots.Clear();
        car=null; cameraTarget=null; Array.Clear(orderMarkers,0,orderMarkers.Length);
        SceneManager.LoadScene("PizzaCity");
    }
    void EnterStage2()
    {
        if(!LocalAuthority || stageNumber != 1 || tutorialStep != TutorialFinalStep) return;
        stageNumber=2;
        campaignDelivered += delivered;
        delivered=0; money=300; engineLevel=capacityLevel=cityLevel=handlingLevel=0;
        pizzasOnboard=3; carPosition=new Vector3(0,.8f,0);
        yaw=speed=steer=pedal=0f; upgradeOpen=gamePaused=devAutoForward=false;
        lastDeliveredHouse=-1; BeginOrderBatch(); BeginStory();
        status="독립 배달원: 새로운 도시에서 사업을 시작하세요!";
        ReloadCity();
    }
    const int TutorialFinalStep = 5;
    void ResetTutorial()
    {
        tutorialStep = 0;
        tutorialExpansionStart = 0;
    }
    void AdvanceTutorial()
    {
        if (stageNumber != 1) return;
        if (tutorialStep == 0 && delivered >= 2) tutorialStep = 1;
        if (tutorialStep == 1 && pizzasOnboard == Capacity &&
            Vector3.Distance(new Vector3(carPosition.x,0,carPosition.z),
                shopPosition + new Vector3(0,0,-10f)) <= 9f) tutorialStep = 2;
        if (tutorialStep == 2 && capacityLevel >= 1) tutorialStep = 3;
        if (tutorialStep == 3 && cityLevel >= 1)
        {
            tutorialExpansionStart = delivered;
            tutorialStep = 4;
        }
        if (tutorialStep == 4 && delivered - tutorialExpansionStart >= 4)
        {
            tutorialStep = TutorialFinalStep;
            status = "튜토리얼 완료! 독립 배달원 자격 획득!";
        }
    }
    string TutorialHint()
    {
        switch (tutorialStep)
        {
            case 0: return "A/D 조향 · W/S 가속/후진. 노란 집 앞에서 정차하여 배달하세요. (" + Mathf.Min(delivered,2) + "/2)";
            case 1: return "피자 가게 앞 도로를 지나 피자를 충전하세요.";
            case 2: return "700원을 모아 가게 앞에서 정차 후 E 키로 적재함을 강화하세요.";
            case 3: return "1,200원을 모아 E 메뉴에서 도시를 1차 확장하세요.";
            case 4: return "확장된 도시에서 추가 배달 4건을 완료하세요. (" + Mathf.Clamp(delivered-tutorialExpansionStart,0,4) + "/4)";
            default: return "축하합니다! 독립 배달원 자격을 얻었습니다. 자유 배달을 계속할 수 있습니다.";
        }
    }
    bool LocalAuthority => soloTest || (net != null && net.IsServer);
    bool busy, upgradeOpen;
    bool gamePaused;
    const string PauseMessage = "PizzaPause";
    int money = 300, engineLevel, capacityLevel, cityLevel, handlingLevel;
    int pizzasOnboard = 3;
    float nextStateSend, nextInputSend;
    readonly Vector3 shopPosition = new Vector3(10,0,10);
    const string UpgradeMessage = "PizzaUpgrade";
    const string LaunchMessage = "PizzaLaunch";
    // House IDs follow the same deterministic grid as BuildWorld (shop excluded).
    readonly List<Vector3> targets = CreateDeliveryHouses();
    readonly List<int> orders = new List<int>(MaxOrders);
    readonly GameObject[] orderMarkers = new GameObject[MaxOrders];
    int lastDeliveredHouse = -1;
    int OrdersPerBatch => (stageNumber == 3 ? 6 : stageNumber == 2 ? 4 : 2) + 2 * Mathf.Clamp(cityLevel,0,2);
    int DeliveryReward => RewardForCity(cityLevel);
    int RewardForCity(int level) => stageNumber == 3 ? (level <= 0 ? 800 : level == 1 ? 1200 : 1600) : stageNumber == 2 ? (level <= 0 ? 500 : level == 1 ? 750 : 1000) : (level <= 0 ? 250 : level == 1 ? 400 : 600);

    static List<Vector3> CreateDeliveryHouses()
    {
        var result = new List<Vector3>();
        for (int x=-5; x<5; x++) for (int z=-5; z<5; z++)
            if (x != 0 || z != 0) result.Add(new Vector3(x*20+10,0,z*20+10));
        return result;
    }
    Vector3 DeliveryStop(int id) => targets[id] + new Vector3(0,0,-7.5f);
    bool HouseUnlocked(int id, int level)
    {
        if (level < 0) return false;
        float limit = regionLimits[Mathf.Clamp(level,0,2)];
        Vector3 house = targets[id], stop = DeliveryStop(id);
        // Keep both the house and the center of its parking zone reachable.
        return !HitsClosure(stop) && Mathf.Abs(house.x) < limit && Mathf.Abs(house.z) < limit &&
               Mathf.Abs(stop.x) <= limit-1.7f && Mathf.Abs(stop.z) <= limit-1.7f;
    }
    int PickHouse(bool preferNewRegion)
    {
        var pool = new List<int>();
        for (int id=0; id<targets.Count; id++)
            if (HouseUnlocked(id,cityLevel) && !orders.Contains(id) && id != lastDeliveredHouse &&
                (!preferNewRegion || !HouseUnlocked(id,cityLevel-1))) pool.Add(id);
        if (pool.Count == 0 && preferNewRegion) return PickHouse(false);
        return pool.Count == 0 ? -1 : pool[UnityEngine.Random.Range(0,pool.Count)];
    }
    void AddOrders(int count, bool preferNewRegion)
    {
        while (count-- > 0 && orders.Count < OrdersPerBatch)
        {
            int id = PickHouse(preferNewRegion);
            if (id < 0) break;
            orders.Add(id);
        }
        RefreshDeliveryMarkers();
    }
    void BeginOrderBatch()
    {
        orders.Clear();
        if (cityLevel > 0) AddOrders(1,true);
        AddOrders(OrdersPerBatch-orders.Count,false);
    }
    int FindDeliveryAtCar()
    {
        if (Mathf.Abs(speed) >= 1.5f || HitsRiver(carPosition)) return -1;
        for (int i=0;i<orders.Count;i++)
        {
            Vector3 stop = DeliveryStop(orders[i]);
            if (Mathf.Abs(carPosition.x-stop.x) <= 4.5f &&
                Mathf.Abs(carPosition.z-stop.z) <= 3f) return i;
        }
        return -1;
    }
    // Nearest-neighbour recommendation using grid/Manhattan distance.
    // Players may deliver to ANY active order, not only the suggested next one.
    List<int> SuggestedRoute()
    {
        var remaining = new List<int>(orders);
        var route = new List<int>(remaining.Count);
        Vector3 from = carPosition;
        while (remaining.Count > 0)
        {
            int best=0; float cost=float.MaxValue;
            for (int i=0;i<remaining.Count;i++)
            {
                Vector3 p=DeliveryStop(remaining[i]);
                float d=RouteDistance(from,p);
                if (d < cost) { cost=d; best=i; }
            }
            int id=remaining[best]; route.Add(id); remaining.RemoveAt(best);
            from=DeliveryStop(id);
        }
        return route;
    }
    void RefreshDeliveryMarkers()
    {
        for (int i=0;i<orderMarkers.Length;i++)
        {
            var obj=orderMarkers[i];
            if (!obj) continue;
            bool active=i<orders.Count;
            obj.SetActive(active);
            if (active) obj.transform.position=DeliveryStop(orders[i])+Vector3.up*1.5f;
        }
    }

    readonly System.Collections.Generic.List<Vector3> buildingCenters =
        new System.Collections.Generic.List<Vector3>();
    GameObject[] closedRoads = new GameObject[3];
    float[] regionLimits = { 48f, 78f, 105f };
    float RegionLimit { get { return regionLimits[Mathf.Clamp(cityLevel, 0, 2)]; } }

    bool HitsBuilding(Vector3 p)
    {
        // Server-authoritative top-down collision: car footprint + building footprint.
        if (HitsClosure(p) || HitsRiver(p) || HitsTraffic(p)) return true;
        foreach (var c in buildingCenters)
            if (Mathf.Abs(p.x-c.x) < (stageNumber==3?5.5f:stageNumber==2?6f:5.0f) && Mathf.Abs(p.z-c.z) < (stageNumber==3?5.2f:stageNumber==2?5.7f:4.8f))
                return true;
        return false;
    }

    void RefreshRoadblocks()
    {
        for (int i=0; i<closedRoads.Length; i++)
            if (closedRoads[i]) closedRoads[i].SetActive(i == Mathf.Clamp(cityLevel,0,2));
    }

    GameObject RoadblockRing(int stage, float limit)
    {
        var root = new GameObject("LOCKED REGION " + (stage+1));
        Color barrier = new Color(.94f,.38f,.22f);
        Color white = new Color(1f,.95f,.78f);
        // Physical movement is restricted by RegionLimit in the server movement loop.
        // Signs/barriers visualize the same limit without relying on Rigidbody physics.
        for (int axis=0;axis<2;axis++)
        for (int sign=-1;sign<=1;sign+=2)
        {
            float edge=sign*limit;
            for(int k=-5;k<=5;k++)
            {
                float lane=k*20;
                if(Mathf.Abs(lane)>limit-5) continue;
                var segment=new GameObject("ROAD CLOSED gate");
                segment.transform.SetParent(root.transform,false);
                segment.transform.position=axis==0
                    ? new Vector3(edge,0,lane) : new Vector3(lane,0,edge);
                Part("Striped barrier",segment.transform,new Vector3(0,1.1f,0),
                     axis==0?new Vector3(.7f,1.0f,7.5f):new Vector3(7.5f,1.0f,.7f),barrier);
                Part("Reflective stripe",segment.transform,new Vector3(0,1.1f,0),
                     axis==0?new Vector3(.75f,.23f,6.7f):new Vector3(6.7f,.23f,.75f),white);
                Part("Post A",segment.transform,
                     axis==0?new Vector3(0,.6f,-3.3f):new Vector3(-3.3f,.6f,0),
                     new Vector3(.6f,1.2f,.6f),new Color(.25f,.30f,.35f));
                Part("Post B",segment.transform,
                     axis==0?new Vector3(0,.6f,3.3f):new Vector3(3.3f,.6f,0),
                     new Vector3(.6f,1.2f,.6f),new Color(.25f,.30f,.35f));
                var board=Part("Unlock sign",segment.transform,new Vector3(0,2.5f,0),
                    axis==0?new Vector3(.5f,1.1f,4.5f):new Vector3(4.5f,1.1f,.5f),
                    new Color(.99f,.75f,.24f));
                RegisterCameraOccluder(segment);
            }
        }
        return root;
    }

    float nextSend;
    const string InputMessage = "PizzaInput";
    const string StateMessage = "PizzaState";

    void Awake()
    {
        if (instance != null && instance != this) { Destroy(gameObject); return; }
        instance = this;
        DontDestroyOnLoad(gameObject);
        SceneManager.sceneLoaded += OnSceneLoaded;
        if (GetComponent<PizzaCuteAudio>() == null)
            gameObject.AddComponent<PizzaCuteAudio>();
        EnsureCamera();
    }

    void OnDestroy()
    {
        if (instance == this) { ClearCameraOccluders(); SceneManager.sceneLoaded -= OnSceneLoaded; instance = null; }
    }

    void EnsureCamera()
    {
        Camera cam = Camera.main;
        if (cam == null)
        {
            var cameraObject = new GameObject("Main Camera");
            cameraObject.tag = "MainCamera";
            cam = cameraObject.AddComponent<Camera>();
        }
        cam.enabled = true;
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(.65f,.82f,.96f);
        // MainMenu is 2D artwork only; hide any 3D objects left in that scene.
        cam.cullingMask = SceneManager.GetActiveScene().name == "MainMenu" ? 0 : -1;
        if (cam.gameObject.GetComponent<AudioListener>() == null &&
            FindFirstObjectByType<AudioListener>() == null)
            cam.gameObject.AddComponent<AudioListener>();
    }

    void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        EnsureCamera();
        if (scene.name == "MainMenu")
        {
            ClearCameraOccluders();
            worldBuilt = false;
            visualInitialized = false;
            car = null;
            Array.Clear(orderMarkers,0,orderMarkers.Length);
            cameraTarget = null;
            foreach (var camera in FindObjectsByType<Camera>(FindObjectsSortMode.None))
                camera.cullingMask = 0;
        }
        if (scene.name == "PizzaCity" && !worldBuilt)
        {
            worldBuilt = true;
            BuildWorld();
        }
    }

    async void Start()
    {
        Application.targetFrameRate = 60;
        if (PlayerPrefs.HasKey("Pizza.Fullscreen"))
            ApplyDisplayMode(PlayerPrefs.GetInt("Pizza.Fullscreen") == 1);
        menuArt = Resources.Load<Texture2D>("PizzaDelivery/MainMenuArt");
        if (SceneManager.GetActiveScene().name == "MainMenu")
            foreach (var camera in FindObjectsByType<Camera>(FindObjectsSortMode.None))
                camera.cullingMask = 0;
        try {
            await UnityServices.InitializeAsync();
            if (!AuthenticationService.Instance.IsSignedIn)
                await AuthenticationService.Instance.SignInAnonymouslyAsync();
            status = "준비 완료. 방을 만들거나 참가하세요.";
        } catch (Exception e) { status = "Unity 서비스 연결 실패: " + e.Message; }
    }

    void SetupNetwork()
    {
        if (net != null) return;
        var go = new GameObject("NetworkManager");
        DontDestroyOnLoad(go);
        transport = go.AddComponent<UnityTransport>();
        net = go.AddComponent<NetworkManager>();
        net.NetworkConfig = new NetworkConfig { NetworkTransport = transport, EnableSceneManagement = false };
        net.OnClientConnectedCallback += id => {
            if (net.IsServer && id != net.LocalClientId) {
                status = "팀원 연결 완료! 방장이 출발할 수 있습니다.";
                SendRole();
            }
        };
        net.OnClientConnectedCallback += id =>
        {
            if (role == 1 && net != null && !net.IsServer &&
                id == net.LocalClientId)
            {
                clientWasConnected = true;
                clientConnectTime = Time.realtimeSinceStartup;
                lastServerMessageTime = Time.realtimeSinceStartup;
            }
        };
        net.OnClientDisconnectCallback += id =>
        {
            // NGO may report the local client ID rather than the server ID
            // when the host goes away. Treat any disconnect as fatal on client.
            if (role == 1 && net != null && !net.IsServer)
                hostDisconnected = true;
        };
        net.OnClientStopped += stopped =>
        {
            if (role == 1) hostDisconnected = true;
        };
        net.OnTransportFailure += () =>
        {
            if (role == 1) hostDisconnected = true;
        };
    }

    async void Host()
    {
        try {
            if (busy || role >= 0) return;
            busy = true;
            menuNotice = "";
            SetupNetwork();
            var allocation = await RelayService.Instance.CreateAllocationAsync(1);
            joinCode = await RelayService.Instance.GetJoinCodeAsync(allocation.AllocationId);
            transport.SetRelayServerData(new RelayServerData(allocation, "dtls"));

            if (!net.StartHost())
                throw new Exception("호스트 시작 실패");
            net.CustomMessagingManager.RegisterNamedMessageHandler(InputMessage, ReceiveInput);
            net.CustomMessagingManager.RegisterNamedMessageHandler(UpgradeMessage, ReceiveUpgrade);
            net.CustomMessagingManager.RegisterNamedMessageHandler(RoleMessage, ReceiveRole);
            net.CustomMessagingManager.RegisterNamedMessageHandler(PauseMessage, ReceivePauseRequest);
            role = 0;
            status = "참가 코드: " + joinCode + " (친구에게 공유)";
        } catch(Exception e) { status = "방 생성 오류: " + e.Message;
            Debug.LogException(e);
        } finally { busy = false; }
    }

    async void Join()
    {
        try {
            if (busy || role >= 0) return;
            busy = true;
            menuNotice = "";
            SetupNetwork();
            var allocation = await RelayService.Instance.JoinAllocationAsync(joinCode.Trim().ToUpperInvariant());
            transport.SetRelayServerData(new RelayServerData(allocation, "dtls"));
            if (!net.StartClient()) throw new Exception("클라이언트 시작 실패");
            net.CustomMessagingManager.RegisterNamedMessageHandler(StateMessage, ReceiveState);
            net.CustomMessagingManager.RegisterNamedMessageHandler(LaunchMessage, ReceiveLaunch);
            net.CustomMessagingManager.RegisterNamedMessageHandler(RoleMessage, ReceiveRole);
            
            role = 1;
            clientWasConnected = net.IsConnectedClient;
            clientConnectTime = Time.realtimeSinceStartup;
            lastServerMessageTime = clientConnectTime;
            status = "서버 연결 중...";
        } catch(Exception e) {
            Debug.LogException(e);
            string errorText = "참가 실패: 코드를 확인하고 다시 시도하세요. (" + e.Message + ")";
            CleanupNetwork();
            role = -1;
            clientWasConnected = false;
            hostDisconnected = false;
            status = errorText;
            menuNotice = errorText;
        } finally {
            busy = false;
        }
    }

    // Pause is owned by the host; Relay heartbeat/state traffic continues.
    void ReceivePauseRequest(ulong sender, FastBufferReader reader)
    {
        if (net == null || !net.IsServer || sender == net.LocalClientId) return;
        reader.ReadValueSafe(out bool requested);
        if (!started || StoryActive) return;
        SetPaused(requested);
    }

    void SetPaused(bool value)
    {
        gamePaused = value;
        if (!value) ClosePauseSettings();
        if (value)
        {
            steer = 0f;
            pedal = 0f;
            speed = 0f;
            devAutoForward = false;
            upgradeOpen = false;
        }
    }

    void RequestPause(bool value)
    {
        if (!started || StoryActive) return;
        if (LocalAuthority) { SetPaused(value); return; }
        if (net == null) return;
        if (!net.IsConnectedClient) return;
        gamePaused = value; // immediate visual feedback; host confirms via state
        using (var writer = new FastBufferWriter(8,Unity.Collections.Allocator.Temp))
        {
            writer.WriteValueSafe(value);
            net.CustomMessagingManager.SendNamedMessage(
                PauseMessage,NetworkManager.ServerClientId,writer);
        }
    }

    void LeaveGameFromPause()
    {
        // Do not freeze Unity Time.timeScale: NGO/Relay need to keep ticking.
        gamePaused = false;
        ReturnToMainMenu();
        if (SceneManager.GetActiveScene().name != "MainMenu")
            SceneManager.LoadScene("MainMenu");
    }

    void ReceiveInput(ulong sender, FastBufferReader reader)
    {
        if (!net.IsServer || sender == net.LocalClientId || StoryActive) return;
        reader.ReadValueSafe(out float p);
        if (hostSteers) pedal = Mathf.Clamp(p,-1,1);
        else steer = Mathf.Clamp(p,-1,1);
    }

    void ReceiveLaunch(ulong sender, FastBufferReader reader)
    {
        if (net == null || net.IsServer || sender != NetworkManager.ServerClientId) return;
        lastServerMessageTime = Time.realtimeSinceStartup;
        reader.ReadValueSafe(out bool launch);
        if (launch && !started) storyPhase=1;
        started = launch;
        status = "배달 시작!";
        OpenGameScene();
    }

    void Launch()
    {
        if (net == null || !net.IsServer || net.ConnectedClientsIds.Count < 2) return;
        carPosition = new Vector3(0,.8f,0);
        yaw = speed = steer = pedal = 0f;
        stageNumber=1; campaignDelivered=0;
        delivered = 0; money = 300;
        engineLevel = capacityLevel = cityLevel = handlingLevel = 0;
        pizzasOnboard = 3;
        lastDeliveredHouse = -1;
        ResetTutorial();
        BeginOrderBatch();
        started = true;
        BeginStory();
        timer = 0; // This tycoon mode has no time limit.
        status = "배달 시작!";
        using (var writer = new FastBufferWriter(8, Unity.Collections.Allocator.Temp))
        {
            writer.WriteValueSafe(true);
            foreach (var id in net.ConnectedClientsIds)
                if (id != net.LocalClientId)
                    net.CustomMessagingManager.SendNamedMessage(LaunchMessage, id, writer);
        }
        OpenGameScene();
    }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
    void StartSoloTest(int selectedStage = 1)
    {
        if (busy || role >= 0 || started) return;
        if (!Application.CanStreamedLevelBeLoaded("PizzaCity"))
        {
            status = "PizzaCity 씬을 빌드 목록에 추가하세요.";
            return;
        }
        CleanupNetwork();
        carPosition = new Vector3(0, .8f, 0);
        yaw = speed = steer = pedal = timer = 0f;
        delivered = 0;
        orders.Clear(); lastDeliveredHouse = -1;
        money = 300;
        engineLevel = capacityLevel = cityLevel = handlingLevel = 0;
        pizzasOnboard = 3;
        gamePaused = upgradeOpen = devAutoForward = false;
        carSnapshots.Clear();
        soloTest = true;
        stageNumber=selectedStage; campaignDelivered=0;
        ResetTutorial();
        BeginOrderBatch();
        started = true;
        BeginStory();
        status = "개발용 1인 테스트";
        OpenGameScene();
    }
#endif

    void OpenGameScene()
    {
        if (loadingGame || SceneManager.GetActiveScene().name == "PizzaCity") return;
        if (!Application.CanStreamedLevelBeLoaded("PizzaCity"))
        {
            status = "PizzaCity 씬이 빌드 목록에 없습니다. Pizza Delivery 메뉴에서 씬 설치를 실행하세요.";
            Debug.LogError(status);
            return;
        }
        loadingGame = true;
        SceneManager.LoadScene("PizzaCity");
    }

    void SendRole()
    {
        if (net == null || !net.IsServer) return;
        using (var writer = new FastBufferWriter(8,Unity.Collections.Allocator.Temp))
        {
            writer.WriteValueSafe(hostSteers);
            foreach (var id in net.ConnectedClientsIds)
                if (id != net.LocalClientId)
                    net.CustomMessagingManager.SendNamedMessage(RoleMessage,id,writer);
        }
    }

    void ReceiveRole(ulong sender, FastBufferReader reader)
    {
        if (net == null || net.IsServer || sender != NetworkManager.ServerClientId) return;
        reader.ReadValueSafe(out bool chosen);
        hostSteers = chosen;
    }

    const int MaxVehicleUpgradeLevel = 5;
    const int MaxCityUpgradeLevel = 2;
    int Capacity { get { return 3 + capacityLevel * 2; } }
    bool UpgradeMaxed(int type)
    {
        switch (type)
        {
            case 0: return engineLevel >= MaxVehicleUpgradeLevel;
            case 1: return capacityLevel >= MaxVehicleUpgradeLevel;
            case 2: return cityLevel >= MaxCityUpgradeLevel;
            case 3: return handlingLevel >= MaxVehicleUpgradeLevel;
            default: return true;
        }
    }
    int UpgradeCost(int type)
    {
        if (type == 0) return 500 * (engineLevel + 1);
        if (type == 1) return 700 * (capacityLevel + 1);
        if (type == 2) return 1200 * (cityLevel + 1);
        return 450 * (handlingLevel + 1);
    }
    bool AtShop()
    {
        Vector3 flat = new Vector3(carPosition.x, 0, carPosition.z);
        return Vector3.Distance(flat, shopPosition) <= 13f && Mathf.Abs(speed) < 1.5f;
    }

    void BuyUpgrade(int type)
    {
        if (!LocalAuthority || !started || StoryActive || !AtShop()) return;
        if (type < 0 || type > 3) return;
        if (UpgradeMaxed(type)) { status = type == 2 ? "도시 확장 완료" : "최대 강화 단계입니다."; return; }
        int price = UpgradeCost(type);
        if (money < price) { status = "돈이 부족합니다."; return; }
        money -= price;
        if (type == 0) engineLevel++;
        else if (type == 1) { capacityLevel++; pizzasOnboard += 2; }
        else if (type == 2) { cityLevel++; RefreshRoadblocks(); AddOrders(2,true); }
        else handlingLevel++;
        status = "업그레이드 구매 완료!";
    }

    void ReceiveUpgrade(ulong sender, FastBufferReader reader)
    {
        if (net == null || !net.IsServer || sender == net.LocalClientId) return;
        reader.ReadValueSafe(out int type);
        BuyUpgrade(type);
    }

    void RequestUpgrade(int type)
    {
        if (!started || UpgradeMaxed(type)) return;
        if (LocalAuthority) { BuyUpgrade(type); return; }
        if (net == null) return;
        if (!net.IsConnectedClient || !AtShop()) return;
        using (var writer = new FastBufferWriter(8, Unity.Collections.Allocator.Temp))
        {
            writer.WriteValueSafe(type);
            net.CustomMessagingManager.SendNamedMessage(UpgradeMessage, NetworkManager.ServerClientId, writer);
        }
    }

    void ReceiveState(ulong sender, FastBufferReader reader)
    {
        if (net == null || net.IsServer || sender != NetworkManager.ServerClientId) return;
        lastServerMessageTime = Time.realtimeSinceStartup;
        clientWasConnected = true;
        reader.ReadValueSafe(out Vector3 p);
        reader.ReadValueSafe(out float y);
        reader.ReadValueSafe(out float s);
        reader.ReadValueSafe(out float t);
        reader.ReadValueSafe(out int d);
        reader.ReadValueSafe(out int cash);
        reader.ReadValueSafe(out int engine);
        reader.ReadValueSafe(out int capacity);
        reader.ReadValueSafe(out int city);
        reader.ReadValueSafe(out int handling);
        reader.ReadValueSafe(out int load);
        reader.ReadValueSafe(out bool launched);
        reader.ReadValueSafe(out bool paused);
        reader.ReadValueSafe(out int incomingStage);
        reader.ReadValueSafe(out campaignDelivered);
        bool stageChanged = stageNumber != incomingStage;
        stageNumber = incomingStage;
        reader.ReadValueSafe(out tutorialStep);
        reader.ReadValueSafe(out tutorialExpansionStart);
        orders.Clear();
        for (int i=0;i<MaxOrders;i++)
        {
            reader.ReadValueSafe(out int id);
            if (id >= 0 && id < targets.Count && !orders.Contains(id)) orders.Add(id);
        }
        for(int i=0;i<TrafficCount;i++) reader.ReadValueSafe(out trafficDistance[i]);
        reader.ReadValueSafe(out int impactSerial);
        reader.ReadValueSafe(out float impactStrength);
        reader.ReadValueSafe(out storyPhase);
        if (impactSerial != collisionSoundSerial)
        {
            if (started && launched && !stageChanged && !paused)
                GetComponent<PizzaCuteAudio>()?.PlayCollision(impactStrength);
            collisionSoundSerial = impactSerial;
        }
        gamePaused = paused;
        if (!paused) ClosePauseSettings();
        // Ignore rare duplicate/late packets only when they would cause a
        // large rewind. Packet time is receive time; sequence is not available.
        float now = Time.realtimeSinceStartup;
        if (carSnapshots.Count > 0 &&
            Vector3.Distance(carSnapshots[carSnapshots.Count-1].position,p) > 90f)
            carSnapshots.Clear(); // teleport / authoritative reset
        carSnapshots.Add(new CarSnapshot {
            receivedAt = now, position = p, rotation = y, velocity = s
        });
        if (carSnapshots.Count > 16) carSnapshots.RemoveAt(0);
        carPosition = p; yaw = y; speed = s; timer = t; delivered = d;
        money = cash; engineLevel = engine; capacityLevel = capacity;
        handlingLevel = handling;
        if (cityLevel != city) { cityLevel = city; RefreshRoadblocks(); }
        pizzasOnboard = load; started = launched;
        if(stageChanged && started && SceneManager.GetActiveScene().name == "PizzaCity")
        { upgradeOpen=false; ReloadCity(); }
        else RefreshDeliveryMarkers();
    }

    // Development shortcut: T toggles forward throttle on the host.
    // Steering still works normally; guest pedal input is ignored while enabled.
    bool devAutoForward;

    void Update()
    {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        if (started && !gamePaused && !StoryActive && role == 0 && SceneManager.GetActiveScene().name == "PizzaCity"
            && Input.GetKeyDown(KeyCode.T))
        {
            devAutoForward = !devAutoForward;
            status = devAutoForward ? "개발용 자동 직진 ON (T: 해제)"
                                    : "개발용 자동 직진 OFF";
            if (!devAutoForward) pedal = 0f;
        }
#endif

        // Fallback: some transport shutdown paths do not invoke the expected
        // OnClientDisconnect callback. Poll only after a successful connection.
        if (role == 1 && net != null && clientWasConnected &&
            !net.IsConnectedClient && !net.IsListening)
            hostDisconnected = true;
        if (role == 1 && net != null && net.IsConnectedClient)
            clientWasConnected = true;

        // Heartbeat: host sends PizzaState every 0.1s even in the lobby.
        // Detect a vanished Editor host even if Relay never raises a disconnect event.
        if (role == 1 && !busy && net != null)
        {
            float now = Time.realtimeSinceStartup;
            if (clientWasConnected &&
                now - lastServerMessageTime > ServerSilenceTimeout)
                hostDisconnected = true;
            else if (!clientWasConnected &&
                now - clientConnectTime > JoinConnectTimeout)
            {
                CleanupNetwork();
                started = false;
                chooseRole = true;
                status = "연결 시간이 초과됐습니다. 참가 코드를 확인하고 다시 시도하세요.";
                menuNotice = status;
            }
        }

        if (hostDisconnected)
        {
            hostDisconnected = false;
            ReturnToMainMenu();
            menuNotice = "방장이 게임을 떠났습니다. 메인 화면으로 돌아왔습니다.";
            status = menuNotice;
            if (SceneManager.GetActiveScene().name != "MainMenu")
                SceneManager.LoadScene("MainMenu");
            return;
        }
        // ESC toggles the cooperative pause panel while in PizzaCity.
        if (started && !StoryActive && SceneManager.GetActiveScene().name == "PizzaCity" &&
            Input.GetKeyDown(KeyCode.Escape))
        {
            if (upgradeOpen) upgradeOpen = false;
            else if (pauseSettingsOpen) ClosePauseSettings();
            else RequestPause(!gamePaused);
            return;
        }
        // ESC behaves like the existing Back / Leave buttons before gameplay.
        if (!started && Input.GetKeyDown(KeyCode.Escape))
        {
            if (exitConfirmOpen) { exitConfirmOpen = false; return; }
            if (howtoOpen) { howtoOpen = false; return; }
            if (settingsOpen) { PlayerPrefs.Save(); settingsOpen = false; return; }
            if (role >= 0 || chooseRole || settingsOpen)
            {
                ReturnToMainMenu();
                return;
            }
        }
        if (!gamePaused && !StoryActive && started && Input.GetKeyDown(KeyCode.E) && AtShop())
            upgradeOpen = !upgradeOpen;
        if (!AtShop()) upgradeOpen = false;

        bool localSteers = role == 0 ? hostSteers : !hostSteers;
        float localAxis = started && !upgradeOpen && !gamePaused && !StoryActive
            ? (localSteers
                ? (Input.GetKey(KeyCode.D)?1:0) - (Input.GetKey(KeyCode.A)?1:0)
                : (Input.GetKey(KeyCode.W)?1:0) - (Input.GetKey(KeyCode.S)?1:0))
            : 0;
        if (soloTest)
        {
            bool canDrive = started && !upgradeOpen && !gamePaused && !StoryActive;
            steer = canDrive ? (Input.GetKey(KeyCode.D)?1:0) - (Input.GetKey(KeyCode.A)?1:0) : 0f;
            pedal = canDrive ? (Input.GetKey(KeyCode.W)?1:0) - (Input.GetKey(KeyCode.S)?1:0) : 0f;
        }
        else if (role == 0)
        {
            if (hostSteers) steer = localAxis;
            else pedal = localAxis;
        }
        if (role == 1 && net != null && net.IsConnectedClient)
        {
            if (Time.time >= nextInputSend)
            {
                nextInputSend = Time.time + .05f;
                using(var writer = new FastBufferWriter(16,Unity.Collections.Allocator.Temp))
                {
                    writer.WriteValueSafe(localAxis);
                    net.CustomMessagingManager.SendNamedMessage(
                        InputMessage,NetworkManager.ServerClientId,writer);
                }
            }
        }

        CheckStoryClear();
        if (LocalAuthority && started && !gamePaused && !StoryActive && worldBuilt)
        {
            TickTraffic();
            float maxSpeed = 16f + engineLevel * 3.2f;
            float effectivePedal = devAutoForward ? 1f : pedal;
            float desiredSpeed = effectivePedal > 0 ? effectivePedal * maxSpeed : effectivePedal * 7f;
            // Scale braking with the engine's maximum speed to keep stopping time consistent.
            bool braking = Mathf.Abs(speed) > 0.001f &&
                (Mathf.Abs(desiredSpeed) < Mathf.Abs(speed) || speed * desiredSpeed < 0f);
            float rate = braking ? 8f * (maxSpeed / 16f) : 8f;
            // Brake to zero before accelerating in the opposite direction.
            float speedTarget = speed * desiredSpeed < 0f ? 0f : desiredSpeed;
            speed = Mathf.MoveTowards(speed, speedTarget, Time.deltaTime * rate);
            // Handling upgrades increase steering responsiveness, especially at low speed.
            float turnRate = 2.7f + handlingLevel * 0.85f;
            float lowSpeedAssist = 0.45f + 0.55f * Mathf.Clamp01(Mathf.Abs(speed) / 8f);
            float turn = steer * speed * turnRate * lowSpeedAssist * Time.deltaTime;
            // Check rotation as well as translation, so a stationary footprint cannot
            // swing through a rail. Small angular steps also avoid tunnelling.
            if (stageNumber == 3)
            {
                int turnSteps = Mathf.Max(1, Mathf.CeilToInt(Mathf.Abs(turn)/2f));
                for (int k=0; k<turnSteps; k++)
                {
                    float candidate = yaw + turn/turnSteps;
                    if (HitsRiver(carPosition,candidate)) { ReportCollision(Mathf.Abs(speed)); break; }
                    yaw = candidate;
                }
            }
            else yaw += turn;
            Vector3 forward = Quaternion.Euler(0,yaw,0) * Vector3.forward;
            float bounds = RegionLimit - 1.7f;
            int moveSteps = stageNumber == 3 ? Mathf.Max(1,Mathf.CeilToInt(Mathf.Abs(speed)*Time.deltaTime/.12f)) : 1;
            for (int k=0; k<moveSteps; k++)
            {
                Vector3 nextPosition = carPosition + forward * speed * Time.deltaTime / moveSteps;
                if (Mathf.Abs(nextPosition.x)>bounds || Mathf.Abs(nextPosition.z)>bounds)
                    ReportCollision(Mathf.Abs(speed));
                nextPosition.x = Mathf.Clamp(nextPosition.x,-bounds,bounds);
                nextPosition.z = Mathf.Clamp(nextPosition.z,-bounds,bounds);
                Vector3 slideX = new Vector3(nextPosition.x,carPosition.y,carPosition.z);
                Vector3 slideZ = new Vector3(carPosition.x,carPosition.y,nextPosition.z);
                bool freeX = !HitsBuilding(slideX);
                bool freeZ = !HitsBuilding(slideZ);
                bool freeFull = !HitsBuilding(nextPosition);
                if (!freeFull) ReportCollision(Mathf.Abs(speed));
                if (freeFull) carPosition=nextPosition;
                else if (freeX) { carPosition=slideX; speed *= .80f; }
                else if (freeZ) { carPosition=slideZ; speed *= .80f; }
                else { speed=0f; break; }
            }
            // Drive-through refill: passing the shop frontage reloads any missing pizzas.
            // The shop is centered at (10,10); the road in front runs along z=0.
            Vector3 shopDriveThrough = new Vector3(shopPosition.x, 0, shopPosition.z - 10f);
            Vector3 carFlat = new Vector3(carPosition.x, 0, carPosition.z);
            if (pizzasOnboard < Capacity &&
                Vector3.Distance(carFlat, shopDriveThrough) <= 9f)
            {
                pizzasOnboard = Capacity;
                status = "피자 가게 앞 통과! 피자 자동 충전 완료";
            }
            int completedOrder = pizzasOnboard > 0 ? FindDeliveryAtCar() : -1;
            if (completedOrder >= 0)
            {
                delivered++;
                pizzasOnboard--;
                money += DeliveryReward;
                speed = 0;
                lastDeliveredHouse = orders[completedOrder];
                orders.RemoveAt(completedOrder);
                if (orders.Count == 0) BeginOrderBatch();
                else RefreshDeliveryMarkers();
                status = "배달 성공! +" + DeliveryReward + "원";
            }
            AdvanceTutorial();
            CheckStoryClear();
        }

        // Send lobby and game state periodically; this also synchronizes money/upgrades.
        if (net != null && net.IsServer && Time.time >= nextStateSend)
        {
            nextStateSend = Time.time + .1f;
            using(var writer = new FastBufferWriter(320,Unity.Collections.Allocator.Temp))
            {
                writer.WriteValueSafe(carPosition);
                writer.WriteValueSafe(yaw);
                writer.WriteValueSafe(speed);
                writer.WriteValueSafe(timer);
                writer.WriteValueSafe(delivered);
                writer.WriteValueSafe(money);
                writer.WriteValueSafe(engineLevel);
                writer.WriteValueSafe(capacityLevel);
                writer.WriteValueSafe(cityLevel);
                writer.WriteValueSafe(handlingLevel);
                writer.WriteValueSafe(pizzasOnboard);
                writer.WriteValueSafe(started);
                writer.WriteValueSafe(gamePaused);
                writer.WriteValueSafe(stageNumber);
                writer.WriteValueSafe(campaignDelivered);
                writer.WriteValueSafe(tutorialStep);
                writer.WriteValueSafe(tutorialExpansionStart);
                for (int i=0;i<MaxOrders;i++) writer.WriteValueSafe(i<orders.Count ? orders[i] : -1);
                for(int i=0;i<TrafficCount;i++) writer.WriteValueSafe(trafficDistance[i]);
                writer.WriteValueSafe(collisionSoundSerial);
                writer.WriteValueSafe(collisionSoundStrength);
                writer.WriteValueSafe(storyPhase);
                foreach(var id in net.ConnectedClientsIds)
                    if(id != net.LocalClientId)
                        net.CustomMessagingManager.SendNamedMessage(StateMessage,id,writer);
            }
        }
        // Rendering is handled in LateUpdate after all network/physics updates.
    }

    // Local camera cutaway. Never disable colliders or synchronize visibility.
    sealed class CameraOccluder
    {
        public GameObject root;
        public Renderer[] renderers;
        public Material[][] originalMaterials;
        public Material[][] fadedMaterials;
        public Bounds bounds;
        public bool faded;
        public float lastBlocked;
    }
    readonly List<CameraOccluder> cameraOccluders = new List<CameraOccluder>();
    readonly Vector3[] cameraSightSamples = new Vector3[3];

    void RegisterCameraOccluder(GameObject root)
    {
        Renderer[] parts = root.GetComponentsInChildren<Renderer>(true);
        if (parts.Length == 0) return;
        Bounds bounds = parts[0].bounds;
        for (int i=1; i<parts.Length; i++) bounds.Encapsulate(parts[i].bounds);
        cameraOccluders.Add(new CameraOccluder {
            root=root, renderers=parts, originalMaterials=new Material[parts.Length][],
            fadedMaterials=new Material[parts.Length][], bounds=bounds
        });
    }

    // Each renderer receives temporary material copies, never modifying shared assets.
    // Keep the original shader/textures and use the transparent blend mode of Lit/Standard.
    Material MakeOcclusionMaterial(Material source, float alpha)
    {
        if (!source) return null;
        Material m = new Material(source);
        bool urp = m.HasProperty("_Surface");
        bool standard = m.HasProperty("_Mode");
        if (urp || standard)
        {
            if (urp)
            {
                m.SetFloat("_Surface", 1f);
                if (m.HasProperty("_Blend")) m.SetFloat("_Blend", 0f);
                if (m.HasProperty("_AlphaClip")) m.SetFloat("_AlphaClip", 0f);
                m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            }
            else m.SetFloat("_Mode", 2f); // Standard: Fade
            if (m.HasProperty("_SrcBlend")) m.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            if (m.HasProperty("_DstBlend")) m.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            if (m.HasProperty("_SrcBlendAlpha")) m.SetInt("_SrcBlendAlpha", (int)UnityEngine.Rendering.BlendMode.One);
            if (m.HasProperty("_DstBlendAlpha")) m.SetInt("_DstBlendAlpha", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            if (m.HasProperty("_ZWrite")) m.SetInt("_ZWrite", 0);
            if (m.HasProperty("_AlphaToMask")) m.SetFloat("_AlphaToMask", 0f);
            m.DisableKeyword("_ALPHATEST_ON");
            m.DisableKeyword("_ALPHAPREMULTIPLY_ON");
            m.DisableKeyword("_ALPHAMODULATE_ON");
            if (standard && !urp) m.EnableKeyword("_ALPHABLEND_ON");
            m.SetOverrideTag("RenderType", "Transparent");
            m.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
            m.SetShaderPassEnabled("ShadowCaster", false);
            m.SetShaderPassEnabled("DepthOnly", false);
            m.SetShaderPassEnabled("DepthNormals", false);
        }
        string colorProperty = m.HasProperty("_BaseColor") ? "_BaseColor" :
                               m.HasProperty("_Color") ? "_Color" : null;
        if (colorProperty != null)
        {
            Color tint = m.GetColor(colorProperty);
            tint.a *= alpha;
            m.SetColor(colorProperty, tint);
        }
        return m;
    }

    void SetOccluderFaded(CameraOccluder item, bool faded)
    {
        if (item.faded == faded) return;
        float alpha = item.root && item.root.name == "Bridge railing" ? .70f : .60f;
        for (int i=0; i<item.renderers.Length; i++)
        {
            Renderer r = item.renderers[i];
            if (faded)
            {
                if (!r) continue;
                Material[] original = r.sharedMaterials;
                Material[] copies = new Material[original.Length];
                for (int j=0; j<original.Length; j++) copies[j] = MakeOcclusionMaterial(original[j], alpha);
                item.originalMaterials[i] = original;
                item.fadedMaterials[i] = copies;
                r.sharedMaterials = copies;
            }
            else
            {
                if (r && item.originalMaterials[i] != null) r.sharedMaterials = item.originalMaterials[i];
                if (item.fadedMaterials[i] != null)
                    foreach (Material m in item.fadedMaterials[i]) if (m) Destroy(m);
                item.originalMaterials[i] = null;
                item.fadedMaterials[i] = null;
            }
        }
        item.faded = faded;
    }

    void ClearCameraOccluders()
    {
        foreach (var item in cameraOccluders) SetOccluderFaded(item,false);
        cameraOccluders.Clear();
    }

    void UpdateCameraOcclusion()
    {
        Vector3 origin = cameraTarget.position;
        Vector3 focus = displayedCarPosition + Vector3.up * 1.4f;
        Vector3 right = cameraTarget.right * .85f;
        cameraSightSamples[0] = focus;
        cameraSightSamples[1] = focus + right;
        cameraSightSamples[2] = focus - right;
        float now = Time.unscaledTime;
        foreach (var item in cameraOccluders)
        {
            if (!item.root || !item.root.activeInHierarchy)
            {
                SetOccluderFaded(item,false);
                continue;
            }
            bool blocked = false;
            for (int i=0; i<cameraSightSamples.Length && !blocked; i++)
            {
                Vector3 delta = cameraSightSamples[i] - origin;
                float distance = delta.magnitude;
                if (distance <= .01f) continue;
                Ray ray = new Ray(origin,delta/distance);
                if (!item.bounds.IntersectRay(ray,out float broadHit) || broadHit >= distance-.05f) continue;
                foreach (Renderer part in item.renderers)
                {
                    if (!part || !part.enabled || !part.gameObject.activeInHierarchy) continue;
                    if (part.bounds.Contains(origin) || (part.bounds.IntersectRay(ray,out float hit) && hit < distance-.05f))
                    { blocked = true; break; }
                }
            }
            if (blocked)
            {
                item.lastBlocked = now;
                SetOccluderFaded(item,true);
            }
            else if (item.faded && now-item.lastBlocked > .18f)
                SetOccluderFaded(item,false);
        }
    }

    void LateUpdate()
    {
        if (!started || car == null) return;
        RenderTraffic();
        bool remote = net != null && net.IsClient && !net.IsServer;
        if (remote && carSnapshots.Count > 0)
        {
            float playbackTime = Time.realtimeSinceStartup - SnapshotPlaybackDelay;
            while (carSnapshots.Count > 2 &&
                   carSnapshots[1].receivedAt <= playbackTime)
                carSnapshots.RemoveAt(0);

            CarSnapshot from = carSnapshots[0];
            Vector3 desiredPosition = from.position;
            float desiredYaw = from.rotation;
            if (carSnapshots.Count > 1)
            {
                CarSnapshot to = carSnapshots[1];
                float duration = Mathf.Max(.001f,to.receivedAt-from.receivedAt);
                float blend = Mathf.Clamp01((playbackTime-from.receivedAt)/duration);
                desiredPosition = Vector3.LerpUnclamped(from.position,to.position,blend);
                desiredYaw = Mathf.LerpAngle(from.rotation,to.rotation,blend);
            }
            else if (playbackTime > from.receivedAt)
            {
                // Very short bounded prediction masks one late packet without
                // letting the car drift indefinitely during a disconnect.
                float predict = Mathf.Min(MaxPredictionTime,
                    playbackTime-from.receivedAt);
                desiredPosition += Quaternion.Euler(0,from.rotation,0) *
                    Vector3.forward * from.velocity * predict;
            }
            displayedCarPosition = desiredPosition;
            displayedYaw = desiredYaw;
            visualInitialized = true;
        }
        else
        {
            // The authoritative host must never chase its own old snapshots.
            displayedCarPosition = carPosition;
            displayedYaw = yaw;
            visualInitialized = true;
        }
        car.transform.SetPositionAndRotation(displayedCarPosition,
            Quaternion.Euler(0,displayedYaw,0));

        if (cameraTarget != null)
        {
            Vector3 desired = displayedCarPosition +
                Quaternion.Euler(0,displayedYaw,0)*new Vector3(0,14,-17);
            float cameraBlend = 1f-Mathf.Exp(-9f*Time.unscaledDeltaTime);
            cameraTarget.position = Vector3.Lerp(cameraTarget.position,desired,cameraBlend);
            cameraTarget.LookAt(displayedCarPosition+Vector3.up*1.5f);
            UpdateCameraOcclusion();
        }
    }

    void CleanupNetwork()
    {
        if (net == null) return;
        var old = net;
        // Set role first so local Shutdown callbacks cannot queue a false host-exit event.
        role = -1;
        net = null;
        transport = null;
        try { if (old.IsListening) old.Shutdown(); }
        catch (Exception e) { Debug.LogWarning("Network shutdown: " + e.Message); }
        if (old != null) Destroy(old.gameObject);
    }

    void ReturnToMainMenu()
    {
        if (busy) return;
        CleanupNetwork();
        if (soloTest)
        {
            carPosition = new Vector3(0,.8f,0);
            yaw = speed = steer = pedal = 0f;
            delivered = 0;
        orders.Clear(); lastDeliveredHouse = -1;
            money = 300;
            engineLevel = capacityLevel = cityLevel = handlingLevel = 0;
            pizzasOnboard = 3;
        }
        orders.Clear(); lastDeliveredHouse = -1;
        soloTest = false;
        storyPhase=0; storyClearShown=false;
        stageNumber=1; campaignDelivered=0;
        ResetTutorial();
        role = -1;
        clientWasConnected = false;
        hostDisconnected = false;
        visualInitialized = false;
        carSnapshots.Clear();
        loadingGame = false;
        chooseRole = false;
        settingsOpen = false;
        ClosePauseSettings();
        howtoOpen = false;
        exitConfirmOpen = false;
        joinCode = "";
        started = false;
        devAutoForward = false;
        upgradeOpen = false;
        gamePaused = false;
        status = "방을 만들거나 코드를 입력하세요.";
    }

    void DrawOrderMap(List<int> route,float ui,float top,Color cream,GUIStyle smallText)
    {
        float size = Mathf.Min(224*ui,Screen.width*.23f);
        float x = Screen.width-size-14*ui;
        float y = top;
        var panel = new Rect(x,y,size,size);
        PastelPanel(panel,cream);
        Rect map = new Rect(x+6*ui,y+6*ui,size-12*ui,size-12*ui);
        float limit = RegionLimit;
        Vector2 MapPoint(Vector3 p) => new Vector2(
            map.x+(p.x+limit)/(2*limit)*map.width,
            map.y+(limit-p.z)/(2*limit)*map.height);
        Color old = GUI.color;
        GUI.color = new Color(.73f,.85f,.66f);
        GUI.DrawTexture(map,Texture2D.whiteTexture);
        GUI.color = new Color(.55f,.59f,.62f);
        for (int lane=-5;lane<=5;lane++)
        {
            float v=lane*20f;
            if (Mathf.Abs(v)>limit) continue;
            Vector2 q=MapPoint(new Vector3(v,0,v));
            float w=Mathf.Max(1f,map.width*(RoadWidth)/(2*limit));
            GUI.DrawTexture(new Rect(Mathf.Max(map.x,q.x-w/2),map.y,Mathf.Min(w,map.xMax-Mathf.Max(map.x,q.x-w/2)),map.height),Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(map.x,Mathf.Max(map.y,q.y-w/2),map.width,Mathf.Min(w,map.yMax-Mathf.Max(map.y,q.y-w/2))),Texture2D.whiteTexture);
        }
        if(stageNumber==2)
        {
            GUI.color=new Color(.9f,.35f,.12f);
            foreach(var c in stage2Closures)
            {
                if(Mathf.Abs(c.x)>=limit || Mathf.Abs(c.z)>=limit) continue;
                Vector2 q=MapPoint(c); bool v=ClosureVertical(c);
                GUI.DrawTexture(new Rect(q.x-(v?6:2)*ui,q.y-(v?2:6)*ui,(v?12:4)*ui,(v?4:12)*ui),Texture2D.whiteTexture);
            }
        }
        if(stageNumber==3)
        {
            Vector2 river=MapPoint(new Vector3(RiverX,0,0));
            float riverWidth=map.width*10f/(2*limit);
            GUI.color=new Color(.22f,.65f,.86f);
            GUI.DrawTexture(new Rect(river.x-riverWidth/2,map.y,riverWidth,map.height),Texture2D.whiteTexture);
            GUI.color=new Color(.4f,.44f,.48f);
            foreach(float z in bridgeLanes)
            {
                if(Mathf.Abs(z)>=limit-2f) continue;
                Vector2 bridge=MapPoint(new Vector3(RiverX,0,z));
                float h=map.height*BridgeWidth/(2*limit);
                GUI.DrawTexture(new Rect(bridge.x-riverWidth/2,bridge.y-h/2,riverWidth,h),Texture2D.whiteTexture);
            }
        }
        Vector2 shop=MapPoint(shopPosition);
        GUI.color = new Color(.95f,.38f,.36f);
        GUI.DrawTexture(new Rect(shop.x-5*ui,shop.y-5*ui,10*ui,10*ui),Texture2D.whiteTexture);
        for(int i=0;i<route.Count;i++)
        {
            Vector2 q=MapPoint(DeliveryStop(route[i]));
            GUI.color=i==0?new Color(1f,.66f,.12f):new Color(1f,.90f,.40f);
            GUI.DrawTexture(new Rect(q.x-7*ui,q.y-7*ui,14*ui,14*ui),Texture2D.whiteTexture);
            GUI.color=Color.white;
            GUI.Label(new Rect(q.x-10*ui,q.y-10*ui,20*ui,20*ui),(i+1).ToString(),smallText);
        }
        if(stageNumber==3)
        {
            GUI.color=new Color(.88f,.88f,.88f);
            for(int i=0;i<ActiveTrafficCount;i++)
            {
                float a; Vector2 q=MapPoint(TrafficPosition(i,trafficDistance[i],out a));
                GUI.DrawTexture(new Rect(q.x-3*ui,q.y-3*ui,6*ui,6*ui),Texture2D.whiteTexture);
            }
        }
        Vector2 carDot=MapPoint(carPosition);
        GUI.color=new Color(.15f,.40f,.95f);
        GUI.DrawTexture(new Rect(carDot.x-4*ui,carDot.y-4*ui,8*ui,8*ui),Texture2D.whiteTexture);
        GUI.color=old;

    }

    void OnGUI()
    {
        string currentScene = SceneManager.GetActiveScene().name;
        if (currentScene != "MainMenu" && currentScene != "PizzaCity") return;
        if (currentScene == "PizzaCity" && !started)
        {
            GUI.Box(new Rect(20,20,520,95),
                "게임은 MainMenu 씬에서 시작하세요.\n" +
                "MainMenu → 방 만들기/참가 → 출발하기 → PizzaCity");
            return;
        }
        if (currentScene == "MainMenu" && started) return;
        GUI.skin.box.normal.textColor = Color.white;
        GUI.skin.box.fontSize = 15;
        GUI.skin.box.alignment = TextAnchor.UpperLeft;
        GUIStyle title = new GUIStyle(GUI.skin.label);
        title.fontSize = 23; title.fontStyle = FontStyle.Bold;
        title.alignment = TextAnchor.MiddleCenter;
        title.normal.textColor = Color.white;
        GUIStyle label = new GUIStyle(GUI.skin.label);
        label.fontSize = 15; label.wordWrap = true;
        label.normal.textColor = Color.white;
        GUIStyle button = new GUIStyle(GUI.skin.button);
        button.fontSize = 16;

        if (!started)
        {
            // Preserve the full illustrated 1672x941 title screen without stretching.
            float imageScale = Mathf.Min(Screen.width / 1672f, Screen.height / 941f);
            Rect artRect = new Rect((Screen.width - 1672f*imageScale)*.5f,
                (Screen.height - 941f*imageScale)*.5f,
                1672f*imageScale, 941f*imageScale);
            GUI.DrawTexture(new Rect(0,0,Screen.width,Screen.height),
                Texture2D.blackTexture);
            if(menuArt) GUI.DrawTexture(artRect,menuArt,ScaleMode.StretchToFill);

            // The illustration has four painted buttons; invisible native GUI.Button
            // hit areas make them functional without drawing a duplicate button.
            float menuScale = Mathf.Clamp(Mathf.Min(Screen.width/1280f,
                Screen.height/720f),.75f,1.6f);
            GUIStyle menuTitle = new GUIStyle(GUI.skin.label);
            menuTitle.fontSize=Mathf.RoundToInt(28*menuScale);
            menuTitle.fontStyle=FontStyle.Bold;
            menuTitle.alignment=TextAnchor.MiddleCenter;
            menuTitle.normal.textColor=new Color(.36f,.19f,.13f);
            GUIStyle menuSub = new GUIStyle(menuTitle);
            menuSub.fontSize=Mathf.RoundToInt(18*menuScale);
            GUIStyle menuButton = new GUIStyle(menuTitle);
            menuButton.fontSize=Mathf.RoundToInt(22*menuScale);

            if(!exitConfirmOpen && !settingsOpen && !howtoOpen && !chooseRole)
            {
                for(int i=0;i<4;i++)
                {
                    Rect clickArea=new Rect(
                        artRect.x+82f*imageScale,
                        artRect.y+(400f+129f*i)*imageScale,
                        566f*imageScale,119f*imageScale);
                    // Hover / press feedback over the painted pill buttons.
                    if(clickArea.Contains(Event.current.mousePosition))
                    {
                        bool pressing=Input.GetMouseButton(0);
                        Rect glow=new Rect(clickArea.x+6f*imageScale,clickArea.y+7f*imageScale,
                            clickArea.width-12f*imageScale,clickArea.height-16f*imageScale);
                        DrawRounded(glow,pressing?new Color(0f,0f,0f,.14f):new Color(1f,1f,1f,.22f),
                            Mathf.FloorToInt(glow.height*.5f));
                    }
                    if(GUI.Button(clickArea,GUIContent.none,GUIStyle.none))
                    {
                        if(i==0) chooseRole=true;
                        else if(i==1) settingsOpen=true;
                        else if(i==2) howtoOpen=true;
                        else exitConfirmOpen=true;
                    }
                }
            }
            if(!string.IsNullOrEmpty(menuNotice))
            {
                Rect note=new Rect(artRect.x+80f*imageScale,
                    artRect.y+914f*imageScale,560f*imageScale,25f*imageScale);
                GUI.Label(note,menuNotice,menuSub);
            }

            // Scale ONLY the MainMenu popups and online lobby.
            // The illustrated title screen and PizzaCity HUD are untouched.
            float menuUiScale = Mathf.Min(2f,
                Mathf.Min((Screen.width - 24f) / 490f,
                          (Screen.height - 24f) / (settingsOpen ? 490f : 385f)));
            menuUiScale = Mathf.Max(settingsOpen ? .25f : .65f, menuUiScale);
            Matrix4x4 previousMenuMatrix = GUI.matrix;
            // Coordinates below already use Screen.width/scale and
            // Screen.height/scale. Translating again pushes the panel off-screen.
            GUI.matrix = Matrix4x4.Scale(
                new Vector3(menuUiScale, menuUiScale, 1f)) * previousMenuMatrix;
            float menuScreenW = Screen.width / menuUiScale;
            float menuScreenH = Screen.height / menuUiScale;
            if (settingsOpen)
            {
                DrawSettings(menuScreenW, menuScreenH, menuTitle, menuSub, menuButton);
                GUI.matrix = previousMenuMatrix;
                return;
            }
            if(exitConfirmOpen || howtoOpen)
            {
                GUI.DrawTexture(new Rect(0,0,menuScreenW,menuScreenH),
                    PastelTexture(new Color(0f,0f,0f,.48f),0));
                float modalW=Mathf.Min(540f,menuScreenW-24f);
                float modalH=310f;
                float mx=(menuScreenW-modalW)*.5f;
                float my=(menuScreenH-modalH)*.5f;
                PastelPanel(new Rect(mx,my,modalW,modalH),
                    new Color(1f,.96f,.87f));
                string modalTitle=exitConfirmOpen?"게임을 종료할까요?":
                    "게임 방법";
                GUI.Label(new Rect(mx+12f,my+15f,modalW-24f,50f),
                    modalTitle,menuTitle);
                string modalText=exitConfirmOpen?"정말 게임을 종료하시겠어요?":
                    "2명이 함께 운전해요!  A/D: 조향, W/S: 가속·브레이크\n"+
                    "집 앞 노란 표시에서 정차하면 배달 완료! 가게 앞에서 피자를 충전해요.\n"+
                    "가게에서 E 키로 차량을 업그레이드하세요.";
                GUIStyle modalLabel=new GUIStyle(menuSub);
                modalLabel.fontSize=17;
                modalLabel.wordWrap=true;
                modalLabel.alignment=TextAnchor.UpperLeft;
                GUI.Label(new Rect(mx+20f,my+80f,
                    modalW-40f,110f),modalText,modalLabel);
                if(exitConfirmOpen)
                {
                    if(PastelMenuButton(new Rect(mx+20f,my+240f,
                        (modalW-50f)*.5f,48f),"종료하기",
                        new Color(1f,.71f,.72f),menuButton))
                    {
#if UNITY_EDITOR
                        UnityEditor.EditorApplication.isPlaying=false;
#else
                        Application.Quit();
#endif
                    }
                    if(PastelMenuButton(new Rect(mx+30f+(modalW-50f)*.5f,
                        my+240f,(modalW-50f)*.5f,48f),
                        "취소",new Color(.68f,.91f,.77f),menuButton))
                        exitConfirmOpen=false;
                }
                else if(PastelMenuButton(new Rect(mx+40f,my+240f,
                    modalW-80f,48f),"돌아가기",
                    new Color(.68f,.91f,.77f),menuButton))
                {
                    settingsOpen=false;
                    howtoOpen=false;
                }
            }
            if(!chooseRole)
            {
                GUI.matrix = previousMenuMatrix;
                return;
            }
            // The lobby panel below shares the same pastel palette.
            // Separate lobby overlay, with host-selected control roles.
            float panelW = Mathf.Min(490f,menuScreenW-20f);
            float px=(menuScreenW-panelW)*.5f;
            float py=Mathf.Max(8f,(menuScreenH-385f)*.5f);
            PastelPanel(new Rect(px,py,panelW,385f),
                new Color(1f,.96f,.87f,.98f));
            title.normal.textColor=new Color(.39f,.23f,.17f);
            label.normal.textColor=new Color(.39f,.23f,.17f);
            button.normal.textColor=new Color(.39f,.23f,.17f);
            button.fontStyle=FontStyle.Bold;
            Color lobbyOrange=new Color(1f,.79f,.42f), lobbyMint=new Color(.68f,.91f,.77f);
            Color lobbyPink=new Color(1f,.75f,.75f), lobbyCream=new Color(1f,.93f,.78f);
            Color lobbyLilac=new Color(.84f,.81f,1f);
            if (role < 0)
            {
                GUI.Label(new Rect(px+10,py+14,panelW-20,42),"친구와 함께 배달하기",title);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                GUI.enabled = !busy;
                if (PastelMenuButton(new Rect(px+20,py+60,(panelW-56)/3,36),
                    "1인 · STAGE 1",lobbyLilac,button))
                {
                    StartSoloTest();
                    GUI.enabled = true;
                    GUI.matrix = previousMenuMatrix;
                    return;
                }
                if (PastelMenuButton(new Rect(px+28+(panelW-56)/3,py+60,(panelW-56)/3,36),"1인 · STAGE 2",lobbyLilac,button))
                { StartSoloTest(2); GUI.enabled=true; GUI.matrix=previousMenuMatrix; return; }
                if(PastelMenuButton(new Rect(px+36+2*(panelW-56)/3,py+60,(panelW-56)/3,36),"1인 · STAGE 3",lobbyLilac,button))
                { StartSoloTest(3); GUI.enabled=true; GUI.matrix=previousMenuMatrix; return; }
                GUI.enabled = true;
#else
                GUI.Label(new Rect(px+20,py+62,panelW-40,28),"방장이 조작 역할을 선택합니다.",label);
#endif
                if (PastelMenuButton(new Rect(px+20,py+102,panelW-40,48),
                    (hostSteers?"방장: A/D 조향  |  친구: W/S 페달":"방장: W/S 페달  |  친구: A/D 조향"),lobbyCream,button))
                    hostSteers=!hostSteers;
                GUI.enabled = !busy;
                if (PastelMenuButton(new Rect(px+20,py+164,panelW-40,43),"방 만들기",lobbyOrange,button)) Host();
                GUI.Label(new Rect(px+20,py+216,panelW-40,24),"친구가 보낸 참가 코드",label);
                Rect codeRect=new Rect(px+20,py+244,panelW-40,34);
                PastelPanel(codeRect,Color.white);
                GUIStyle codeField=new GUIStyle(GUI.skin.textField);
                codeField.normal.background=codeField.hover.background=
                    codeField.focused.background=codeField.active.background=null;
                codeField.normal.textColor=codeField.hover.textColor=
                    codeField.focused.textColor=codeField.active.textColor=new Color(.39f,.23f,.17f);
                codeField.fontSize=18; codeField.fontStyle=FontStyle.Bold;
                codeField.alignment=TextAnchor.MiddleCenter;
                Color previousCursor=GUI.skin.settings.cursorColor;
                GUI.skin.settings.cursorColor=new Color(.39f,.23f,.17f);
                joinCode = GUI.TextField(codeRect,joinCode,12,codeField).ToUpperInvariant();
                GUI.skin.settings.cursorColor=previousCursor;
                if (PastelMenuButton(new Rect(px+20,py+288,panelW-40,42),"코드로 참가",lobbyMint,button)) Join();
                GUI.enabled = true;
                GUI.Label(new Rect(px+20,py+339,panelW-140,34),status,label);
                GUI.enabled = !busy;
                if (PastelMenuButton(new Rect(px+panelW-110,py+339,90,34),
                    "뒤로가기",lobbyPink,button)) ReturnToMainMenu();
                GUI.enabled = true;
            }
            else
            {
                bool teammate = net != null && net.IsServer &&
                    net.ConnectedClientsIds.Count >= 2;
                GUI.Label(new Rect(px+10,py+16,panelW-20,44),"팀원 대기실",title);
                GUI.Label(new Rect(px+20,py+72,panelW-40,54),
                    role==0 ? "참가 코드: "+joinCode+"\n친구에게 코드를 알려주세요."
                            : "방장에게 연결했습니다.\n출발을 기다리는 중입니다.",label);
                GUI.Label(new Rect(px+20,py+150,panelW-40,54),
                    "방장: "+(hostSteers?"A/D 조향":"W/S 페달")+
                    "\n참가자: "+(hostSteers?"W/S 페달":"A/D 조향"),label);
                if (role==0)
                {
                    if (PastelMenuButton(new Rect(px+20,py+220,panelW-40,40),
                        "역할 서로 바꾸기",lobbyCream,button))
                    { hostSteers=!hostSteers; SendRole(); }
                    GUI.enabled = teammate;
                    if (PastelMenuButton(new Rect(px+20,py+280,panelW-40,55),
                        teammate?"출발하기!":"팀원 기다리는 중...",lobbyOrange,button)) Launch();
                    GUI.enabled = true;
                }
                else GUI.Label(new Rect(px+20,py+270,panelW-40,52),
                    "방장이 역할을 정하고 출발하면\n자동으로 게임이 시작됩니다.",label);
                GUI.Label(new Rect(px+20,py+350,panelW-140,30),status,label);
                if (PastelMenuButton(new Rect(px+panelW-110,py+346,90,34),
                    "나가기",lobbyPink,button)) ReturnToMainMenu();
            }
            GUI.matrix = previousMenuMatrix;
            return;
        }
        if (SceneManager.GetActiveScene().name != "PizzaCity") return;
        if (StoryActive) { DrawStory(); return; }
        if (gamePaused) { DrawPauseMenu(); return; }
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        if (role == 0 && devAutoForward)
            GUI.Box(new Rect(Mathf.Max(10,Screen.width-265),10,255,38),
                "개발용 자동 직진 ON  |  T: 중지");
#endif
        // Pastel pizza-tycoon HUD. IMGUI is used to preserve the existing scene setup.
        float ui = Mathf.Clamp(Mathf.Min(Screen.width / 1280f, Screen.height / 720f), .6f, 1.25f);
        GUIStyle cardText = new GUIStyle(GUI.skin.label);
        cardText.fontSize = Mathf.RoundToInt(17 * ui);
        cardText.fontStyle = FontStyle.Bold;
        cardText.normal.textColor = new Color(.33f,.22f,.22f);
        cardText.alignment = TextAnchor.MiddleCenter;
        GUIStyle smallText = new GUIStyle(cardText);
        smallText.fontSize = Mathf.RoundToInt(12 * ui);
        smallText.fontStyle = FontStyle.Normal;
        GUIStyle bigText = new GUIStyle(cardText);
        bigText.fontSize = Mathf.RoundToInt(23 * ui);

        float left = 14f * ui, top = 14f * ui;
        float cardW = 112f * ui, cardH = 67f * ui, gap = 7f * ui;
        Color cream = new Color(1f,.97f,.87f);
        Color orange = new Color(1f,.73f,.34f);
        Color pink = new Color(1f,.79f,.78f);
        Color mint = new Color(.72f,.91f,.82f);
        PastelPanel(new Rect(left,top,cardW,cardH),cream);
        PastelPanel(new Rect(left+cardW+gap,top,cardW,cardH),pink);
        PastelPanel(new Rect(left+(cardW+gap)*2,top,cardW,cardH),mint);
        GUI.Label(new Rect(left,top+6*ui,cardW,21*ui),"배달 완료",smallText);
        GUI.Label(new Rect(left,top+27*ui,cardW,40*ui),delivered+"건",bigText);
        GUI.Label(new Rect(left+cardW+gap,top+6*ui,cardW,21*ui),"보유 금액",smallText);
        GUI.Label(new Rect(left+cardW+gap,top+27*ui,cardW,40*ui),money.ToString("N0")+"원",bigText);
        GUI.Label(new Rect(left+(cardW+gap)*2,top+6*ui,cardW,21*ui),"피자 재고",smallText);
        GUI.Label(new Rect(left+(cardW+gap)*2,top+27*ui,cardW,40*ui),
            pizzasOnboard+" / "+Capacity,bigText);

        // "+500원" popup that floats up from the money card after a delivery.
        // Driven by the synced delivery count, so both host and guest see it.
        if (Event.current.type == EventType.Layout)
        {
            if (lastSeenDelivered >= 0 && delivered > lastSeenDelivered)
            {
                rewardPopupAmount = (delivered - lastSeenDelivered) * DeliveryReward;
                rewardPopupTime = Time.unscaledTime;
            }
            lastSeenDelivered = delivered;
        }
        float popupAge = Time.unscaledTime - rewardPopupTime;
        if (popupAge >= 0f && popupAge < RewardPopupDuration)
        {
            float k = popupAge / RewardPopupDuration;
            float alpha = 1f - k*k;
            GUIStyle popup = new GUIStyle(bigText);
            popup.fontSize = Mathf.RoundToInt(26 * ui);
            Rect popupRect = new Rect(left+cardW+gap, top+cardH+4*ui-34*ui*k, cardW, 36*ui);
            popup.normal.textColor = new Color(.25f,.18f,.12f,.55f*alpha);
            GUI.Label(new Rect(popupRect.x+1.5f*ui,popupRect.y+1.5f*ui,popupRect.width,popupRect.height),
                "+"+rewardPopupAmount.ToString("N0")+"원",popup);
            popup.normal.textColor = new Color(.18f,.62f,.32f,alpha);
            GUI.Label(popupRect,"+"+rewardPopupAmount.ToString("N0")+"원",popup);
        }

        float infoW = 3*cardW+2*gap;
        PastelPanel(new Rect(left,top+cardH+8*ui,infoW,34*ui),cream);
        GUI.Label(new Rect(left+4*ui,top+cardH+9*ui,infoW-8*ui,30*ui),
            "엔진 Lv."+engineLevel+"    핸들링 Lv."+handlingLevel+
            "    적재함 Lv."+capacityLevel,smallText);

        float tutorialY = top + cardH + 50*ui;
        float tutorialW = Mathf.Min(infoW, Screen.width-2*left);
        PastelPanel(new Rect(left,tutorialY,tutorialW,96*ui),
            (stageNumber==1 ? tutorialStep == TutorialFinalStep : stageNumber==2 ? Stage2Cleared : Stage3Cleared) ? mint : cream);
        GUI.Label(new Rect(left+6*ui,tutorialY+3*ui,tutorialW-12*ui,25*ui),
            stageNumber==3 ? (Stage3Cleared ? "STAGE 3 · 최종 클리어!" : "STAGE 3 · 대도시 진출") : stageNumber==2 ? (Stage2Cleared ? "STAGE 2 · 사업 성공!" : "STAGE 2 · 독립 배달원") :
            tutorialStep == TutorialFinalStep ? "STAGE 1 · 튜토리얼 완료!" :
            "STAGE 1 · 수습 배달원  " + (tutorialStep+1) + "/5",cardText);
        GUIStyle tutorialText = new GUIStyle(smallText);
        tutorialText.wordWrap = true;
        GUI.Label(new Rect(left+8*ui,tutorialY+28*ui,tutorialW-16*ui,50*ui),
            stageNumber==3 ? "도시 확장 "+cityLevel+"/2 · 보유 자금 "+money+"/"+Stage3Goal+"원\n"+(Stage3Cleared?"최고의 피자 배달 업체! 총 배달 "+(campaignDelivered+delivered)+"건":"다리를 이용해 강 건너 배달하세요.") : stageNumber==2 ? "도시 확장 "+cityLevel+"/2 · 보유 자금 "+money+"/"+Stage2Goal+"원\n"+(Stage2Cleared?"옆 도시 진출 자격 획득!":"공사 구간을 우회하며 배달하세요.") : TutorialHint(),tutorialText);
        float goalProgress = stageNumber==1 ? Mathf.Clamp01(tutorialStep/(float)TutorialFinalStep) :
            .5f*Mathf.Clamp01(cityLevel/2f)+.5f*Mathf.Clamp01(money/(float)(stageNumber==2?Stage2Goal:Stage3Goal));
        HudBar(new Rect(left+12*ui,tutorialY+80*ui,tutorialW-24*ui,8*ui),goalProgress,mint);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        if (soloTest && started && !gamePaused && !upgradeOpen &&
            ((stageNumber == 1 && tutorialStep != TutorialFinalStep) ||
             (stageNumber == 2 && !Stage2Cleared) || (stageNumber == 3 && !Stage3Cleared)))
        {
            if (GUI.Button(new Rect(left,tutorialY+100*ui,tutorialW,38*ui),"개발용 · 현재 스테이지 강제 클리어"))
            {
                if (stageNumber == 1) tutorialStep = TutorialFinalStep;
                else if (stageNumber >= 2)
                {
                    cityLevel = 2;
                    money = Mathf.Max(money, stageNumber==3?Stage3Goal:Stage2Goal);
                    RefreshRoadblocks();
                    BeginOrderBatch();
                }
                status = "개발용 클리어 처리 완료";
                return;
            }
        }
#endif

        var route = SuggestedRoute();
        Vector3 nextStop = pizzasOnboard == 0 ? shopPosition + new Vector3(0,0,-10f) :
            route.Count > 0 ? DeliveryStop(route[0]) : carPosition;
        Vector3 toTarget = nextStop - carPosition;
        toTarget.y = 0;
        float meters = toTarget.magnitude;
        float heading = Mathf.DeltaAngle(yaw,
            Mathf.Atan2(toTarget.x,toTarget.z) * Mathf.Rad2Deg);
        string direction = Mathf.Abs(heading) < 25f ? "↑ 직진" :
            Mathf.Abs(heading) > 155f ? "↓ 뒤쪽" :
            heading > 0 ? "→ 오른쪽" : "← 왼쪽";
        float guideW = Mathf.Min(290*ui,Screen.width-24*ui);
        float guideX = Mathf.Max(left+infoW+12*ui,(Screen.width-guideW)*.5f);
        PastelPanel(new Rect(guideX,top,guideW,83*ui),orange);
        GUI.Label(new Rect(guideX+8*ui,top+6*ui,guideW-16*ui,37*ui),
            (pizzasOnboard == 0 ? "피자 충전  " : "추천 목적지  ")+Mathf.CeilToInt(meters)+"m",bigText);
        GUI.Label(new Rect(guideX+8*ui,top+43*ui,guideW-16*ui,32*ui),
            direction+" · 남은 주문 "+orders.Count+"/"+OrdersPerBatch+" · "+DeliveryReward+"원",smallText);
        DrawOrderMap(route,ui,top,cream,smallText);

        float bottomY = Screen.height - 57*ui;
        float speedW = 190*ui;
        float speedX = Screen.width-speedW-left;
        PastelPanel(new Rect(speedX,bottomY-37*ui,speedW,80*ui),cream);
        GUI.Label(new Rect(speedX,bottomY-34*ui,speedW,38*ui),Mathf.RoundToInt(Mathf.Abs(speed)*3.6f)+" km/h",bigText);
        Rect speedTrack = new Rect(speedX+12*ui,bottomY+10*ui,speedW-24*ui,12*ui);
        HudBar(speedTrack,Mathf.Abs(speed)/(16f+engineLevel*3.2f),orange);

        if (AtShop())
        {
            float hintW = Mathf.Min(360*ui,Screen.width-20*ui);
            float hintX = (Screen.width-hintW)*.5f;
            PastelPanel(new Rect(hintX,Screen.height-110*ui,hintW,42*ui),mint);
            GUI.Label(new Rect(hintX,Screen.height-108*ui,hintW,38*ui),
                "피자 가게 도착!  E : 업그레이드",cardText);
        }

        if (upgradeOpen && !gamePaused)
        {
            float w = Mathf.Min(510*ui,Screen.width-24f);
            float h = 480*ui;
            float x = (Screen.width-w)*.5f;
            float y = Mathf.Max(8f,(Screen.height-h)*.5f);
            GUI.DrawTexture(new Rect(0,0,Screen.width,Screen.height),
                PastelTexture(new Color(0f,0f,0f,.50f),0));
            PastelPanel(new Rect(x,y,w,h),cream);
            GUI.Label(new Rect(x+16*ui,y+10*ui,w-32*ui,44*ui),
                "PIZZA GARAGE  ·  업그레이드",bigText);
            GUI.Label(new Rect(x+16*ui,y+53*ui,w-32*ui,29*ui),
                "보유 "+money+"원   |   E / ESC 키로 닫기",cardText);
            string[] names = {
                "엔진  Lv."+engineLevel+"/"+MaxVehicleUpgradeLevel,
                "적재함  Lv."+capacityLevel+"/"+MaxVehicleUpgradeLevel,
                "도시 확장  Lv."+cityLevel+"/"+MaxCityUpgradeLevel,
                "핸들링  Lv."+handlingLevel+"/"+MaxVehicleUpgradeLevel
            };
            string[] effects = {
                "최대 속도 / 제동력 증가", "피자 적재량 +2",
                "주문 +2 / 배달 "+RewardForCity(Mathf.Min(cityLevel+1,2))+"원", "회전 반응 향상"
            };
            Color[] colors = { orange, pink, mint, new Color(.84f,.81f,1f) };
            for (int i=0;i<4;i++)
            {
                float cy = y+(92+i*90)*ui;
                Rect item = new Rect(x+16*ui,cy,w-32*ui,82*ui);
                PastelPanel(item,colors[i]);
                GUIStyle nameStyle = new GUIStyle(cardText);
                nameStyle.alignment = TextAnchor.MiddleLeft;
                GUI.Label(new Rect(item.x+15*ui,cy+5*ui,item.width-135*ui,32*ui),
                    names[i],nameStyle);
                GUIStyle effectStyle = new GUIStyle(smallText);
                effectStyle.alignment = TextAnchor.MiddleLeft;
                GUI.Label(new Rect(item.x+15*ui,cy+37*ui,item.width-135*ui,24*ui),
                    UpgradeMaxed(i) ? "최대 단계 달성" : effects[i],effectStyle);
                int currentLevel = i==0 ? engineLevel : i==1 ? capacityLevel : i==2 ? cityLevel : handlingLevel;
                int cap = i==2 ? MaxCityUpgradeLevel : MaxVehicleUpgradeLevel;
                float segmentW = 17*ui;
                for(int level=0;level<cap;level++)
                    DrawRounded(new Rect(item.x+15*ui+level*(segmentW+3*ui),cy+65*ui,segmentW,7*ui),level<currentLevel?new Color(.34f,.25f,.20f):new Color(1f,1f,1f,.65f),3);
                bool maxed = UpgradeMaxed(i);
                bool affordable = money >= UpgradeCost(i);
                GUI.enabled = !maxed && affordable;
                GUIStyle buy = new GUIStyle(cardText);
                buy.fontSize = Mathf.RoundToInt(15*ui);
                buy.fontStyle = FontStyle.Bold;
                buy.normal.textColor = new Color(.3f,.2f,.2f);
                if (PastelMenuButton(new Rect(item.xMax-120*ui,cy+15*ui,108*ui,42*ui),
                    maxed ? "MAX" : UpgradeCost(i).ToString("N0")+"원",
                    maxed ? new Color(.85f,.85f,.85f) : Color.white,buy))
                    RequestUpgrade(i);
                GUI.enabled = true;
                if(!maxed && !affordable) GUI.Label(new Rect(item.xMax-120*ui,cy+57*ui,108*ui,20*ui),"자금 부족",smallText);
            }
        }
    }

    void ClosePauseSettings()
    {
        if (!pauseSettingsOpen) return;
        pauseSettingsOpen = false;
        PlayerPrefs.Save();
    }

    void DrawPauseMenu()
    {
        float scale = Mathf.Min(2f, Mathf.Min(Screen.width / 510f, Screen.height / (pauseSettingsOpen ? 490f : 410f)));
        if (scale <= 0f) return;
        Matrix4x4 previousMatrix = GUI.matrix;
        try
        {
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale,scale,1f)) * previousMatrix;
            float w = Screen.width / scale, h = Screen.height / scale;
            GUIStyle title = new GUIStyle(GUI.skin.label);
            title.fontSize = 30; title.fontStyle = FontStyle.Bold;
            title.alignment = TextAnchor.MiddleCenter;
            title.normal.textColor = new Color(.36f,.20f,.16f);
            GUIStyle label = new GUIStyle(title);
            label.fontSize = 16; label.fontStyle = FontStyle.Normal;
            GUIStyle button = new GUIStyle(title); button.fontSize = 20;
            if (pauseSettingsOpen)
            {
                DrawSettings(w,h,title,label,button,true);
                return;
            }
            GUI.DrawTexture(new Rect(0,0,w,h),PastelTexture(new Color(0f,0f,0f,.55f),0));
            float pw=460f, ph=350f, x=(w-pw)*.5f, y=(h-ph)*.5f;
            PastelPanel(new Rect(x,y,pw,ph),new Color(1f,.96f,.87f));
            GUI.Label(new Rect(x+10,y+15,pw-20,50),"일시정지",title);
            GUI.Label(new Rect(x+10,y+69,pw-20,38),soloTest ? "1인 테스트가 일시정지되었습니다." : "두 플레이어의 운행이 일시정지되었습니다.",label);
            if (PastelMenuButton(new Rect(x+28,y+120,pw-56,55),"계속하기",new Color(.68f,.92f,.77f),button))
                RequestPause(false);
            else if (PastelMenuButton(new Rect(x+28,y+187,pw-56,55),"설정",new Color(1f,.83f,.55f),button))
                pauseSettingsOpen = true;
            else if (PastelMenuButton(new Rect(x+28,y+254,pw-56,55),"나가기",new Color(1f,.75f,.75f),button))
                LeaveGameFromPause();
        }
        finally { GUI.matrix = previousMatrix; }
    }

    void DrawStory()
    {
        bool clear=storyPhase==2;
        float scale=Mathf.Min(Screen.width/780f,Screen.height/510f);
        float w=720f*scale,h=440f*scale;
        float x=(Screen.width-w)*.5f,y=(Screen.height-h)*.5f;
        GUI.DrawTexture(new Rect(0,0,Screen.width,Screen.height),PastelTexture(new Color(.08f,.06f,.04f,.76f),0));
        PastelPanel(new Rect(x,y,w,h),new Color(1f,.96f,.87f));
        GUIStyle heading=new GUIStyle(GUI.skin.label);
        heading.alignment=TextAnchor.MiddleCenter; heading.fontStyle=FontStyle.Bold;
        heading.fontSize=Mathf.Max(12,Mathf.RoundToInt(28*scale)); heading.normal.textColor=new Color(.35f,.19f,.12f);
        GUIStyle body=new GUIStyle(heading); body.fontStyle=FontStyle.Normal; body.wordWrap=true;
        body.fontSize=Mathf.Max(10,Mathf.RoundToInt(19*scale));
        GUIStyle small=new GUIStyle(body); small.fontSize=Mathf.Max(9,Mathf.RoundToInt(15*scale));
        string name=stageNumber==1?"수습 배달원":stageNumber==2?"독립 배달원":"대도시 진출";
        string title=clear?(stageNumber==3?"PIZZA DELIVERY MASTER":"STAGE "+stageNumber+" CLEAR"):"STAGE "+stageNumber+"  ·  "+name;
        string story;
        if (!clear) story=stageNumber==1?"피자 배달 업체에 오신 것을 환영합니다!\n두 사람이 힘을 합쳐 운전, 배달, 재고 충전과 강화를 익혀 보세요.":stageNumber==2?"수습 기간을 마친 두 사람은 드디어 자신만의 가게를 열었습니다.\n공사 구간을 우회하며 사업을 성장시켜 보세요.":"성공한 두 사람은 더 큰 시장을 찾아 옆 도시로 왔습니다.\n강과 다리, 움직이는 차량 사이에서 최고의 배달 업체가 되어 보세요.";
        else story=stageNumber==1?"축하합니다! 수습 배달원 과정을 마쳤습니다.\n이제 여러분만의 피자 가게를 운영할 차례입니다.":stageNumber==2?"피자 가게가 큰 성공을 거두었습니다!\n더 넓은 시장이 기다리는 옆 도시로 진출하세요.":"두 사람의 협동으로 최고의 피자 배달 업체가 탄생했습니다!\n모든 스테이지를 완료했습니다.";
        string detail=clear?"이번 도시 배달 "+delivered+"건  ·  전체 배달 "+(campaignDelivered+delivered)+"건\n보유 자금 "+money.ToString("N0")+"원":stageNumber==1?"목표: 튜토리얼 5단계 완료":stageNumber==2?"목표: 도시 2차 확장 · 보유 자금 15,000원":"목표: 도시 2차 확장 · 보유 자금 30,000원";
        GUI.Label(new Rect(x+16*scale,y+20*scale,w-32*scale,55*scale),title,heading);
        GUI.Label(new Rect(x+35*scale,y+88*scale,w-70*scale,135*scale),story,body);
        PastelPanel(new Rect(x+35*scale,y+232*scale,w-70*scale,75*scale),new Color(.75f,.91f,.81f));
        GUI.Label(new Rect(x+40*scale,y+234*scale,w-80*scale,71*scale),detail,small);
        string action=!clear?"배달 시작":stageNumber==1?"독립 가게 운영 시작":stageNumber==2?"옆 도시 진출":"계속 플레이";
        if (LocalAuthority)
        {
            if (PastelMenuButton(new Rect(x+35*scale,y+333*scale,w-70*scale,55*scale),action,new Color(1f,.79f,.42f),body)) AdvanceStory();
        }
        else GUI.Label(new Rect(x+35*scale,y+333*scale,w-70*scale,55*scale),"방장이 진행하면 함께 이동합니다.",small);
        if (clear && stageNumber<3) GUI.Label(new Rect(x+15*scale,y+393*scale,w-30*scale,32*scale),"다음 도시에서는 자금과 차량 강화가 초기화됩니다.",small);
    }

    static readonly Vector2Int[] WindowSizes = {
        new Vector2Int(800,450), new Vector2Int(960,540),
        new Vector2Int(1280,720), new Vector2Int(1600,900),
        new Vector2Int(1920,1080), new Vector2Int(2560,1440)
    };

    int WindowSizeIndex()
    {
        int index = Mathf.Clamp(PlayerPrefs.GetInt("Pizza.WindowSize",2),0,WindowSizes.Length-1);
        Resolution desktop = Screen.currentResolution;
        while (index > 0 && (WindowSizes[index].x > desktop.width || WindowSizes[index].y > desktop.height)) index--;
        return index;
    }

    void ApplyDisplayMode(bool fullscreen)
    {
        if (fullscreen)
        {
            Resolution desktop = Screen.currentResolution;
            Screen.SetResolution(desktop.width,desktop.height,FullScreenMode.FullScreenWindow);
        }
        else
        {
            Vector2Int size = WindowSizes[WindowSizeIndex()];
            Screen.SetResolution(size.x,size.y,FullScreenMode.Windowed);
        }
        PlayerPrefs.SetInt("Pizza.Fullscreen",fullscreen ? 1 : 0);
        PlayerPrefs.Save();
    }

    void DrawSettings(float w, float h, GUIStyle title, GUIStyle label, GUIStyle button, bool inPause = false)
    {
        GUI.DrawTexture(new Rect(0,0,w,h), PastelTexture(new Color(0,0,0,.48f),0));
        float pw = Mathf.Min(460f,w-24f), ph = 450f;
        float x = (w-pw)*.5f, y = (h-ph)*.5f;
        PastelPanel(new Rect(x,y,pw,ph),new Color(1f,.96f,.87f));
        GUI.Label(new Rect(x,y+10,pw,42),"설정",title);
        GUIStyle left = new GUIStyle(label); left.alignment = TextAnchor.MiddleLeft; left.fontSize = 16;
        float bgm = PizzaCuteAudio.BgmVolume, sfx = PizzaCuteAudio.SfxVolume;
        GUI.Label(new Rect(x+24,y+58,pw-48,26),"배경음악  " + Mathf.RoundToInt(bgm*100) + "%",left);
        float b = GUI.HorizontalSlider(new Rect(x+24,y+88,pw-48,24),bgm,0f,1f);
        GUI.Label(new Rect(x+24,y+117,pw-48,26),"효과음  " + Mathf.RoundToInt(sfx*100) + "%",left);
        float s = GUI.HorizontalSlider(new Rect(x+24,y+147,pw-48,24),sfx,0f,1f);
        if (!Mathf.Approximately(b,bgm)) PizzaCuteAudio.BgmVolume = b;
        if (!Mathf.Approximately(s,sfx)) PizzaCuteAudio.SfxVolume = s;
        GUI.Label(new Rect(x+24,y+178,pw-48,28),"화면 모드",left);
        float bw = (pw-58)*.5f;
        bool full = Screen.fullScreenMode != FullScreenMode.Windowed;
        if (PastelMenuButton(new Rect(x+24,y+210,bw,42),"창 모드" + (!full ? " ✓" : ""),!full ? new Color(.68f,.91f,.77f) : Color.white,button))
        {
            ApplyDisplayMode(false);
        }
        if (PastelMenuButton(new Rect(x+34+bw,y+210,bw,42),"전체 화면" + (full ? " ✓" : ""),full ? new Color(.68f,.91f,.77f) : Color.white,button))
        {
            ApplyDisplayMode(true);
        }
        int index = WindowSizeIndex();
        Vector2Int selected = WindowSizes[index];
        GUI.Label(new Rect(x+24,y+260,pw-48,26),full ? "해상도 (창 모드에서 변경)" : "창 모드 해상도",left);
        bool oldEnabled = GUI.enabled;
        GUI.enabled = oldEnabled && !full && index > 0;
        if (PastelMenuButton(new Rect(x+24,y+292,55,42),"<",Color.white,button))
        {
            PlayerPrefs.SetInt("Pizza.WindowSize",index-1);
            ApplyDisplayMode(false);
        }
        Resolution monitor = Screen.currentResolution;
        GUI.enabled = oldEnabled && !full && index+1 < WindowSizes.Length &&
            WindowSizes[index+1].x <= monitor.width && WindowSizes[index+1].y <= monitor.height;
        if (PastelMenuButton(new Rect(x+pw-79,y+292,55,42),">",Color.white,button))
        {
            PlayerPrefs.SetInt("Pizza.WindowSize",index+1);
            ApplyDisplayMode(false);
        }
        GUI.enabled = oldEnabled;
        GUIStyle center = new GUIStyle(left); center.alignment = TextAnchor.MiddleCenter;
        GUI.Label(new Rect(x+82,y+292,pw-164,42),selected.x+" × "+selected.y,center);
        GUI.Label(new Rect(x+24,y+343,pw-48,28),full ? "전체 화면은 모니터 해상도를 사용합니다." : "현재 창: "+Screen.width+" × "+Screen.height,center);
        if (PastelMenuButton(new Rect(x+24,y+385,pw-48,48),"저장하고 돌아가기",new Color(.68f,.91f,.77f),button))
        {
            PlayerPrefs.Save();
            if (inPause) ClosePauseSettings();
            else settingsOpen = false;
        }
    }

    static readonly System.Collections.Generic.Dictionary<string,Texture2D> pastelCache =
        new System.Collections.Generic.Dictionary<string,Texture2D>();

    static Texture2D PastelTexture(Color color,int radius)
    {
        string key = ColorUtility.ToHtmlStringRGBA(color)+":"+radius;
        Texture2D texture;
        if (pastelCache.TryGetValue(key,out texture)) return texture;
        const int size=64;
        texture = new Texture2D(size,size,TextureFormat.RGBA32,false);
        texture.filterMode = FilterMode.Bilinear;
        texture.wrapMode = TextureWrapMode.Clamp;
        Color[] pixels = new Color[size*size];
        float r = Mathf.Clamp(radius,0,30);
        for(int y=0;y<size;y++) for(int x=0;x<size;x++)
        {
            float dx=Mathf.Max(Mathf.Abs(x-31.5f)-(31.5f-r),0);
            float dy=Mathf.Max(Mathf.Abs(y-31.5f)-(31.5f-r),0);
            Color c=color;
            c.a*=Mathf.Clamp01(r+0.5f-Mathf.Sqrt(dx*dx+dy*dy));
            pixels[y*size+x]=c;
        }
        texture.SetPixels(pixels);
        texture.Apply(false,true);
        pastelCache[key]=texture;
        return texture;
    }

    // Pastel button with hover / press / disabled feedback.
    // The label style should be a label-type style (no background); a
    // button-type style is also accepted because its backgrounds are ignored.
    static GUIStyle buttonTextStyle;
    static bool PastelMenuButton(Rect rect,string text,Color color,GUIStyle style)
    {
        bool enabled = GUI.enabled;
        Event e = Event.current;
        bool hover = enabled && rect.Contains(e.mousePosition);
        bool pressed = hover && Input.GetMouseButton(0);
        Rect body = pressed ? new Rect(rect.x+1.5f,rect.y+2f,rect.width-3f,rect.height-3f) : rect;
        Color fill = enabled ? color : Color.Lerp(color,new Color(.80f,.78f,.76f),.65f);
        PastelPanel(body,fill);
        Rect inner = new Rect(body.x+2,body.y+2,body.width-4,body.height-4);
        if (pressed) DrawRounded(inner,new Color(0f,0f,0f,.10f),11);
        else if (hover) DrawRounded(inner,new Color(1f,1f,1f,.28f),11);
        bool clicked = GUI.Button(rect,GUIContent.none,GUIStyle.none);

        if (buttonTextStyle == null) buttonTextStyle = new GUIStyle();
        buttonTextStyle.font = style.font;
        buttonTextStyle.fontSize = style.fontSize;
        buttonTextStyle.fontStyle = style.fontStyle;
        buttonTextStyle.alignment = TextAnchor.MiddleCenter;
        buttonTextStyle.wordWrap = style.wordWrap;
        buttonTextStyle.richText = style.richText;
        Color textColor = style.normal.textColor;
        if (!enabled) textColor.a *= .55f;
        buttonTextStyle.normal.textColor = textColor;
        GUI.Label(body,text,buttonTextStyle);
        return clicked;
    }

    static void HudBar(Rect rect,float progress,Color fill)
    {
        DrawRounded(rect,new Color(.35f,.28f,.24f,.25f),4);
        float width=rect.width*Mathf.Clamp01(progress);
        if(width>0) DrawRounded(new Rect(rect.x,rect.y,width,rect.height),fill,4);
    }

    static void PastelPanel(Rect rect,Color color)
    {
        DrawRounded(rect,new Color(.32f,.22f,.22f,.25f),13);
        Rect inner = new Rect(rect.x+2,rect.y+2,rect.width-4,rect.height-4);
        DrawRounded(inner,color,11);
    }

    // 9-slice rounded rectangle: corner radius stays the same size in pixels
    // no matter how wide or tall the panel is (no more stretched corners).
    static readonly Dictionary<string,GUIStyle> roundedStyles = new Dictionary<string,GUIStyle>();
    static void DrawRounded(Rect rect,Color color,int radius)
    {
        if (Event.current.type != EventType.Repaint || rect.width <= 0f || rect.height <= 0f) return;
        int r = Mathf.Min(radius,Mathf.FloorToInt(Mathf.Min(rect.width,rect.height)*.5f));
        if (r <= 0) { GUI.DrawTexture(rect,Texture2D.whiteTexture,ScaleMode.StretchToFill,true,0f,color,0f,0f); return; }
        string key = ColorUtility.ToHtmlStringRGBA(color)+":"+r;
        GUIStyle style;
        // A scene load (e.g. entering Stage 2) runs UnloadUnusedAssets. If the
        // texture was destroyed, rebuild it instead of drawing nothing.
        if (!roundedStyles.TryGetValue(key,out style) || style.normal.background == null)
        {
            style = new GUIStyle();
            style.normal.background = RoundedTexture(color,r);
            style.border = new RectOffset(r+1,r+1,r+1,r+1);
            roundedStyles[key] = style;
        }
        style.Draw(rect,GUIContent.none,false,false,false,false);
    }

    static Texture2D RoundedTexture(Color color,int r)
    {
        int size = 2*r+4;
        var texture = new Texture2D(size,size,TextureFormat.RGBA32,false);
        texture.hideFlags = HideFlags.DontUnloadUnusedAsset; // survive scene loads
        texture.filterMode = FilterMode.Bilinear;
        texture.wrapMode = TextureWrapMode.Clamp;
        Color[] pixels = new Color[size*size];
        for (int y=0;y<size;y++) for (int x=0;x<size;x++)
        {
            float px = x+.5f, py = y+.5f;
            float dx = Mathf.Max(r-px,px-(size-r),0f);
            float dy = Mathf.Max(r-py,py-(size-r),0f);
            Color c = color;
            c.a *= Mathf.Clamp01(r+.5f-Mathf.Sqrt(dx*dx+dy*dy));
            pixels[y*size+x] = c;
        }
        texture.SetPixels(pixels);
        texture.Apply(false,true);
        return texture;
    }

    GameObject Cube(string name,Vector3 pos,Vector3 scale,Color color,Transform parent=null)
    {
        var g=GameObject.CreatePrimitive(PrimitiveType.Cube);g.name=name;g.transform.position=pos;g.transform.localScale=scale;
        if(parent) g.transform.SetParent(parent,true);
        g.GetComponent<Renderer>().material.color=color;
        if (name == "Construction barrier" || name == "Reflective construction stripe" || name == "Bridge railing")
            RegisterCameraOccluder(g);
        return g;
    }
    GameObject Model(string path,Vector3 pos,float scale,Transform parent=null)
    {
        var prefab=Resources.Load<GameObject>(path);
        if(!prefab) return null;
        var g=Instantiate(prefab,pos,Quaternion.identity,parent);g.transform.localScale=Vector3.one*scale;
        return g;
    }
    // Casual visual overhaul. Network/Relay code above is unchanged.
    GameObject Shape(string name, PrimitiveType type, Transform parent,
        Vector3 localPosition, Vector3 localScale, Color color)
    {
        GameObject obj = GameObject.CreatePrimitive(type);
        obj.name = name;
        obj.transform.SetParent(parent, false);
        obj.transform.localPosition = localPosition;
        obj.transform.localScale = localScale;
        var renderer = obj.GetComponent<Renderer>();
        renderer.material = new Material(Shader.Find("Universal Render Pipeline/Lit") ??
                                         Shader.Find("Standard"));
        renderer.material.color = color;
        return obj;
    }

    GameObject Part(string name, Transform parent, Vector3 position,
        Vector3 scale, Color color)
    {
        return Shape(name, PrimitiveType.Cube, parent, position, scale, color);
    }

    // Imported building visuals only: simulation still uses the original building centers.
    readonly HashSet<string> reportedAssets = new HashSet<string>();
    void ReportModel(string assetName, bool success)
    {
        if (!reportedAssets.Add(assetName)) return;
        if (success) Debug.Log("[PizzaAssets] FBX loaded: " + assetName);
        else Debug.LogWarning("[PizzaAssets] Missing or invalid model: Resources/PizzaDelivery/Models/" + assetName + " (fallback or skipped)");
    }
    bool TryBuildingAsset(Transform parent, string assetName, Vector3 maxSize)
    {
        GameObject prefab = Resources.Load<GameObject>("PizzaDelivery/Models/" + assetName);
        if (!prefab) { ReportModel(assetName,false); return false; }
        GameObject holder = new GameObject(assetName + " visual holder");
        holder.transform.SetParent(parent, false);
        GameObject visual = Instantiate(prefab, holder.transform, false);
        visual.SetActive(true);
        foreach (Collider c in visual.GetComponentsInChildren<Collider>(true)) c.enabled = false;
        // FBX axis conversion can reverse the front. The exported empty marks the door side.
        foreach (Transform t in visual.GetComponentsInChildren<Transform>(true))
        {
            if (!t.name.StartsWith("FrontDirection", StringComparison.Ordinal)) continue;
            Vector3 front = holder.transform.InverseTransformPoint(t.position)
                          - holder.transform.InverseTransformPoint(visual.transform.position);
            if (new Vector2(front.x, front.z).sqrMagnitude > .00001f)
                holder.transform.localRotation = Quaternion.Euler(0, 180f - Mathf.Atan2(front.x, front.z)*Mathf.Rad2Deg, 0);
            break;
        }
        Bounds bounds = new Bounds(); bool found = false;
        foreach (MeshRenderer r in visual.GetComponentsInChildren<MeshRenderer>(true))
        {
            MeshFilter mf = r.GetComponent<MeshFilter>();
            if (!mf || !mf.sharedMesh || mf.sharedMesh.vertexCount == 0) continue;
            for (Transform t = r.transform; t != holder.transform; t = t.parent) t.gameObject.SetActive(true);
            r.enabled = true; r.forceRenderingOff = false;
            r.receiveShadows = true;
            Bounds mesh = mf.sharedMesh.bounds;
            for (int x=-1;x<=1;x+=2) for (int y=-1;y<=1;y+=2) for (int z=-1;z<=1;z+=2)
            {
                Vector3 corner = mesh.center + Vector3.Scale(mesh.extents,new Vector3(x,y,z));
                Vector3 point = parent.InverseTransformPoint(r.transform.TransformPoint(corner));
                if (!found) { bounds = new Bounds(point,Vector3.zero); found = true; }
                else bounds.Encapsulate(point);
            }
        }
        Vector3 size = bounds.size;
        if (found && size.x > .000001f && size.y > .000001f && size.z > .000001f &&
            !float.IsNaN(size.sqrMagnitude) && !float.IsInfinity(size.sqrMagnitude))
        {
            // Fit to the old footprint; height is fitted separately to preserve stage silhouettes.
            float horizontal = Mathf.Min(maxSize.x/size.x,maxSize.z/size.z);
            // Rotation is a multiple of 90 degrees. Uniform horizontal scale is axis independent.
            holder.transform.localScale = new Vector3(horizontal,maxSize.y/size.y,horizontal);
            holder.transform.localPosition = -Vector3.Scale(new Vector3(bounds.center.x,bounds.min.y,bounds.center.z),
                new Vector3(horizontal,maxSize.y/size.y,horizontal));
            ReportModel(assetName,true);
            return true;
        }
        holder.SetActive(false); Destroy(holder);
        ReportModel(assetName,false);
        return false;
    }

    void MakeHouse(Vector3 location, int variant)
    {
        Color[] walls = {
            new Color(.99f,.81f,.69f), new Color(.73f,.87f,.96f),
            new Color(.99f,.93f,.68f), new Color(.83f,.80f,.96f),
            new Color(.78f,.94f,.80f)
        };
        Color[] roofs = {
            new Color(.91f,.39f,.34f), new Color(.34f,.65f,.78f),
            new Color(.94f,.57f,.27f), new Color(.62f,.46f,.75f)
        };
        var root = new GameObject("Pastel House " + variant);
        root.transform.position = location;
        root.transform.localScale = stageNumber>=2 ? new Vector3(stageNumber==3?.86f:.98f,.95f,stageNumber==3?.86f:.98f) : Vector3.one * .79f;
        float height = stageNumber==3 ? 10f+(variant%5)*2.5f : stageNumber==2 ? 6.5f+(variant%4)*1.2f : 3.9f + (variant % 3) * .4f;
        string assetName = (stageNumber == 3 ? "Tower_" : stageNumber == 2 ? "Apartment_" : "House_") + (variant % 5 + 1).ToString("00");
        if (TryBuildingAsset(root.transform, assetName, new Vector3(9f,height+.75f,8f)))
        { RegisterCameraOccluder(root); return; }
        Part("House body", root.transform, new Vector3(0,height/2,0),
             new Vector3(8,height,7), walls[variant % walls.Length]);
        Part("Flat cartoon roof", root.transform, new Vector3(0,height+.25f,0),
             new Vector3(9,.65f,8), roofs[variant % roofs.Length]);
        Part("Roof accent", root.transform, new Vector3(0,height+.65f,0),
             new Vector3(7.6f,.2f,6.6f), Color.white);
        Part("Front door", root.transform, new Vector3(0,1.25f,-3.56f),
             new Vector3(1.45f,2.5f,.14f), new Color(.54f,.39f,.31f));
        for (int side=-1; side<=1; side+=2)
        {
            Part("Window trim", root.transform, new Vector3(side*2.45f,2.85f,-3.57f),
                 new Vector3(1.85f,1.75f,.16f), Color.white);
            Part("Blue window", root.transform, new Vector3(side*2.45f,2.85f,-3.68f),
                 new Vector3(1.48f,1.4f,.08f), new Color(.40f,.78f,.92f));
        }
        if(stageNumber==3)
            for(float floor=5f;floor<height-1f;floor+=2.4f)
                for(int side=-1;side<=1;side++)
                    Part("Tower window",root.transform,new Vector3(side*2.5f,floor,-3.58f),new Vector3(1.5f,1.25f,.12f),new Color(.35f,.69f,.86f));
        Part("Front step",root.transform,new Vector3(0,.13f,-4.05f),
             new Vector3(2.6f,.26f,1.25f),new Color(.90f,.87f,.79f));
        RegisterCameraOccluder(root);
    }

    // Fit foliage entirely inside the block, outside the conservative house footprint.
    // Use the rear corners so the delivery entrance remains clear.
    void TryPlaceTree(Vector3 block, int index)
    {
        float blockEdge = (20f - RoadWidth) * .5f;
        float houseScale = stageNumber == 1 ? .79f : stageNumber == 2 ? .98f : .86f;
        float houseHalfX = 4.5f * houseScale;
        float houseHalfZ = 4f * houseScale;
        const float clearance = .12f;
        foreach (float width in new float[]{2.6f,2.2f,1.8f,1.4f,1.0f,.8f,.65f,.5f})
        {
            float half = width*.5f;
            float offset = blockEdge-half-clearance;
            if (offset <= 0f) continue;
            // AABB separation on either axis guarantees even square crowns cannot intersect.
            if (offset-half < houseHalfX+clearance && offset-half < houseHalfZ+clearance) continue;
            float side = index%2==0 ? 1f : -1f;
            Vector3 position = block + new Vector3(side*offset,0,offset);
            if (stageNumber==3 && Mathf.Abs(position.x-RiverX)<7f+half) continue;
            MakeTree(position,index,width);
            return;
        }
        // Dense blocks do not have enough room for a tree without obstructing the road.
    }

    void MakeTree(Vector3 position, int index, float width)
    {
        var root = new GameObject("Round Tree " + index);
        root.transform.position = position;
        root.transform.localScale = new Vector3(width/3.5f, Mathf.Max(.48f,width/3.5f), width/3.5f);
        if (TryBuildingAsset(root.transform,"Props/Tree_"+(Mathf.Abs(index)%6+1),new Vector3(3.5f,5f,3.5f))) { RegisterCameraOccluder(root); return; }
        Shape("Trunk",PrimitiveType.Cylinder,root.transform,new Vector3(0,1.2f,0),
              new Vector3(.42f,1.2f,.42f),new Color(.59f,.39f,.26f));
        Shape("Round foliage",PrimitiveType.Sphere,root.transform,new Vector3(0,3.35f,0),
              new Vector3(3.5f,3.4f,3.5f),
              index%2==0 ? new Color(.37f,.75f,.49f) : new Color(.56f,.83f,.48f));
        RegisterCameraOccluder(root);
    }

    void MakePizzaShop(Vector3 position)
    {
        var root = new GameObject("PIZZA SHOP");
        root.transform.position = position;
        root.transform.localScale = Vector3.one * .82f;
        if (TryBuildingAsset(root.transform, "PizzaShop", new Vector3(10f,7.4f,9f)))
        { RegisterCameraOccluder(root); return; }
        Part("Shop body",root.transform,new Vector3(0,2.5f,0),
             new Vector3(9,5,8),new Color(1f,.87f,.69f));
        Part("Tomato roof",root.transform,new Vector3(0,5.2f,0),
             new Vector3(10,.65f,9),new Color(.91f,.31f,.28f));
        Part("Shop front",root.transform,new Vector3(0,2.3f,-4.07f),
             new Vector3(6,3.6f,.18f),new Color(.47f,.78f,.87f));
        Part("Shop door",root.transform,new Vector3(0,1.35f,-4.2f),
             new Vector3(1.9f,2.7f,.2f),new Color(.94f,.67f,.35f));
        Part("Sign background",root.transform,new Vector3(0,5.95f,-3.1f),
             new Vector3(6,1.35f,.55f),new Color(.99f,.70f,.27f));
        // TextMesh is built in, so this label requires no downloaded fonts.
        var label = new GameObject("PIZZA sign text");
        label.transform.SetParent(root.transform,false);
        label.transform.localPosition = new Vector3(-1.3f,5.73f,-3.42f);
        label.transform.localRotation = Quaternion.identity;
        var text = label.AddComponent<TextMesh>();
        text.text = "PIZZA";
        text.fontSize = 80;
        text.characterSize = .19f;
        text.color = new Color(.52f,.23f,.19f);
        RegisterCameraOccluder(root);
    }

    void MakeCar()
    {
        car = new GameObject("Cute Pizza Delivery Car");
        car.transform.position = carPosition;
        car.transform.localScale = Vector3.one * 1.45f;
        Transform root = car.transform;
        GameObject model = Resources.Load<GameObject>("PizzaDelivery/Models/PizzaCar");
        if (model != null)
        {
            // Keep the gameplay root unchanged; normalize only the imported visual.
            GameObject holder = new GameObject("PizzaCar visual holder");
            holder.transform.SetParent(root, false);
            GameObject visual = Instantiate(model, holder.transform, false);
            visual.name = "PizzaCar visual";
            visual.SetActive(true);
            foreach (Collider c in visual.GetComponentsInChildren<Collider>(true)) c.enabled = false;
            Bounds bounds = new Bounds();
            bool found = false;
            foreach (MeshRenderer r in visual.GetComponentsInChildren<MeshRenderer>(true))
            {
                MeshFilter mf = r.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null || mf.sharedMesh.vertexCount == 0) continue;
                r.gameObject.SetActive(true);
                r.enabled = true;
                r.forceRenderingOff = false;
                Bounds meshBounds = mf.sharedMesh.bounds;
                for (int x = -1; x <= 1; x += 2)
                for (int y = -1; y <= 1; y += 2)
                for (int z = -1; z <= 1; z += 2)
                {
                    Vector3 corner = meshBounds.center + Vector3.Scale(meshBounds.extents, new Vector3(x,y,z));
                    Vector3 point = holder.transform.InverseTransformPoint(r.transform.TransformPoint(corner));
                    if (!found) { bounds = new Bounds(point, Vector3.zero); found = true; }
                    else bounds.Encapsulate(point);
                }
            }
            float length = Mathf.Max(bounds.size.x, bounds.size.z);
            if (found && length > .000001f && !float.IsInfinity(length) && !float.IsNaN(length))
            {
                // Align the longer horizontal axis with the direction of travel (+Z).
                if (bounds.size.x > bounds.size.z)
                    holder.transform.localRotation = Quaternion.Euler(0,90,0);
                float scale = 4.4f / length;
                holder.transform.localScale = Vector3.one * scale;
                Vector3 anchor = new Vector3(bounds.center.x, bounds.min.y, bounds.center.z);
                holder.transform.localPosition = new Vector3(0,-.50f,0) - holder.transform.localRotation * (anchor * scale);
                Debug.Log("PizzaCar FBX loaded: bounds=" + bounds.size + ", normalized scale=" + scale);
                return;
            }
            holder.SetActive(false);
            Destroy(holder);
            Debug.LogWarning("PizzaCar FBX has no usable mesh. Using original car.");
        }
        else Debug.LogWarning("PizzaCar FBX not found in Resources/PizzaDelivery/Models/PizzaCar. Using original car.");
        Color red = new Color(.95f,.32f,.28f);
        Part("Chassis",root,new Vector3(0,.35f,0),new Vector3(2.6f,.75f,4.2f),red);
        Part("Rounded cabin",root,new Vector3(0,1.15f,-.35f),
             new Vector3(2.22f,1.1f,2.25f),new Color(1f,.65f,.40f));
        Part("Windshield",root,new Vector3(0,1.3f,.83f),
             new Vector3(1.9f,.72f,.13f),new Color(.48f,.83f,.95f));
        Part("Rear window",root,new Vector3(0,1.3f,-1.53f),
             new Vector3(1.8f,.7f,.12f),new Color(.48f,.83f,.95f));
        for (int side=-1;side<=1;side+=2)
        {
            Part("Side window",root,new Vector3(side*1.13f,1.3f,-.35f),
                 new Vector3(.1f,.65f,1.5f),new Color(.48f,.83f,.95f));
            for (int axle=-1;axle<=1;axle+=2)
            {
                var wheel = Shape("Wheel",PrimitiveType.Cylinder,root,
                    new Vector3(side*1.33f,-.03f,axle*1.27f),
                    new Vector3(.55f,.18f,.55f),new Color(.16f,.18f,.22f));
                wheel.transform.localRotation = Quaternion.Euler(0,0,90);
            }
            Part("Headlight",root,new Vector3(side*.87f,.46f,2.13f),
                 new Vector3(.5f,.28f,.12f),new Color(1f,.95f,.64f));
        }
        Part("PIZZA roof box",root,new Vector3(0,2.03f,-.35f),
             new Vector3(1.8f,.62f,1.2f),new Color(1f,.83f,.27f));
    }

    readonly Dictionary<Color,Material> roadSurfaceMaterials = new Dictionary<Color,Material>();
    GameObject RoadSurface(string name, Vector3 position, Vector3 size, Color color)
    {
        GameObject obj = GameObject.CreatePrimitive(PrimitiveType.Cube);
        obj.name = name; obj.transform.position = position; obj.transform.localScale = size;
        Renderer r = obj.GetComponent<Renderer>();
        if (!roadSurfaceMaterials.TryGetValue(color,out Material mat) || !mat)
        {
            mat = new Material(r.sharedMaterial);
            mat.color = color;
            if(mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness",.12f);
            if(mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness",.12f);
            roadSurfaceMaterials[color] = mat;
        }
        r.sharedMaterial = mat;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = true;
        Collider c = obj.GetComponent<Collider>();
        if(c) c.enabled = false; // movement uses the existing manual collision tests
        return obj;
    }

    void BuildWorld()
    {
        ClearCameraOccluders();
        buildingCenters.Clear();
        var sun = new GameObject("Sunny Directional Light").AddComponent<Light>();
        sun.type = LightType.Directional;
        sun.color = new Color(1f,.94f,.84f);
        sun.intensity = .95f;
        sun.transform.rotation = Quaternion.Euler(48,-35,0);
        sun.shadows = LightShadows.Soft;
        sun.shadowStrength = .78f;
        sun.shadowBias = .055f;
        sun.shadowNormalBias = .35f;
        RenderSettings.sun = sun;
        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
        RenderSettings.ambientSkyColor = new Color(.55f,.62f,.70f);
        RenderSettings.ambientEquatorColor = new Color(.37f,.40f,.43f);
        RenderSettings.ambientGroundColor = new Color(.25f,.29f,.23f);
        RenderSettings.ambientIntensity = 1f;
        RenderSettings.reflectionIntensity = .35f;
        QualitySettings.shadows = ShadowQuality.All;
        QualitySettings.shadowResolution = ShadowResolution.High;
        QualitySettings.shadowDistance = 65f;
        QualitySettings.shadowCascades = 4;
        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.ExponentialSquared;
        RenderSettings.fogColor = new Color(.72f,.82f,.89f);
        RenderSettings.fogDensity = .006f;

        Color asphalt = stageNumber == 3 ? new Color(.25f,.29f,.34f) : new Color(.29f,.32f,.36f);
        Color grass = new Color(.43f,.65f,.35f);
        Color curb = new Color(.68f,.69f,.65f);
        Color paint = new Color(.94f,.89f,.75f);
        RoadSurface("Mint green ground",new Vector3(0,-.4f,0),new Vector3(224,.7f,224),grass);
        for(int i=-5;i<=5;i++)
        {
            float lane=i*20;
            RoadSurface("Horizontal road",new Vector3(0,.01f,lane),new Vector3(220,.08f,RoadWidth),asphalt);
            RoadSurface("Vertical road",new Vector3(lane,.02f,0),new Vector3(RoadWidth,.08f,220),asphalt);
            // Markings stop before each intersection. Nothing changes the driving bounds.
            for(int j=-5;j<5;j++)
            {
                float mid=j*20+10;
                float segment=20f-RoadWidth-.7f;
                RoadSurface("Road X dash",new Vector3(mid,.071f,lane),new Vector3(2.6f,.012f,.14f),paint);
                RoadSurface("Road Z dash",new Vector3(lane,.072f,mid),new Vector3(.14f,.012f,2.6f),paint);
                foreach(int side in new[]{-1,1})
                {
                    float edge=side*(RoadWidth*.5f-.15f);
                    RoadSurface("Road edge X",new Vector3(mid,.072f,lane+edge),new Vector3(segment,.012f,.14f),curb);
                    RoadSurface("Road edge Z",new Vector3(lane+edge,.073f,mid),new Vector3(.14f,.012f,segment),curb);
                }
            }
        }
        int n=0;
        for(int x=-5;x<5;x++) for(int z=-5;z<5;z++)
        {
            Vector3 block = new Vector3(x*20+10,0,z*20+10);
            if(Mathf.Abs(block.x)>107 || Mathf.Abs(block.z)>107) continue;
            buildingCenters.Add(block);
            if(x==0 && z==0) MakePizzaShop(block);
            else MakeHouse(block,n++);
            if((x+z)%2==0 && !(x==0 && z==0))
                TryPlaceTree(block,n);
        }
        for(int x=-5;x<5;x++) for(int z=-5;z<5;z++)
        {
            if((x+z)%3!=0) continue;
            if(x==0 && z==0) continue;
            float edge=(20f-RoadWidth)*.5f;
            float houseScale=stageNumber==1?.79f:stageNumber==2?.98f:.86f;
            float lampWidth=Mathf.Min(1.2f,edge-4f*houseScale-.25f);
            if(lampWidth<.45f) continue;
            float offset=edge-lampWidth*.5f-.12f;
            var lamp=new GameObject("Streetlight visual");
            lamp.transform.position=new Vector3(x*20+10-offset,0,z*20+10-offset);
            if(stageNumber==3 && Mathf.Abs(lamp.transform.position.x-RiverX)<7f+lampWidth*.5f) { Destroy(lamp); continue; }
            if(!TryBuildingAsset(lamp.transform,"Props/Streetlight_"+(Mathf.Abs(x+z)%4+1),new Vector3(lampWidth,4.5f,lampWidth))) Destroy(lamp);
            else RegisterCameraOccluder(lamp);
        }
        if(stageNumber==2)
        {
            foreach(var c in stage2Closures)
            {
                bool v=ClosureVertical(c);
                Cube("Construction barrier",c+Vector3.up*.8f,new Vector3(v?RoadWidth:1.2f,1.6f,v?1.2f:RoadWidth),new Color(.95f,.45f,.12f));
                for(int k=-3;k<=3;k+=2)
                    Cube("Reflective construction stripe",c+new Vector3(v?k:0,1.1f,v?0:k),new Vector3(v?.8f:1.3f,.45f,v?1.3f:.8f),Color.white);
            }
        }
        if(stageNumber==3)
        {
            Cube("River",new Vector3(RiverX,.12f,0),new Vector3(10f,.08f,224f),new Color(.19f,.53f,.68f));
            foreach(float z in bridgeLanes)
            {
                Cube("Bridge deck",new Vector3(RiverX,.19f,z),new Vector3(14f,.1f,BridgeWidth),asphalt);
                foreach(int sign in new[]{-1,1})
                    Cube("Bridge railing",new Vector3(RiverX,.65f,z+sign*BridgeRailOffset),new Vector3(14f,.8f,.25f),new Color(.85f,.87f,.89f));
            }
        }
        for(int stage=0;stage<3;stage++)
            closedRoads[stage]=RoadblockRing(stage,regionLimits[stage]);
        RefreshRoadblocks();

        // Distinctive delivery targets, synchronized by the existing network logic.
        MakeCar();
        BuildTraffic();
        for (int i=0;i<orderMarkers.Length;i++)
        {
            var marker = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            orderMarkers[i] = marker;
            marker.name = "Golden delivery target";
            marker.transform.position = Vector3.zero;
            marker.transform.localScale = new Vector3(4,1.5f,4);
            marker.GetComponent<Renderer>().material.color = new Color(1f,.78f,.16f);
            // Tall visible beacon and a floating delivery label.
            var beacon = Part("Delivery beacon",marker.transform,
                new Vector3(0,5.5f,0),new Vector3(.10f,9.5f,.10f),
                new Color(1f,.82f,.18f));
            var top = Shape("Beacon top",PrimitiveType.Sphere,marker.transform,
                new Vector3(0,10.3f,0),new Vector3(.65f,1.0f,.65f),
                new Color(1f,.92f,.25f));
            var sign = new GameObject("Delivery label");
            sign.transform.SetParent(marker.transform,false);
            sign.transform.localPosition = new Vector3(0,11.2f,0);
            var text = sign.AddComponent<TextMesh>();
            text.text = "PIZZA DELIVERY";
            text.fontSize = 70;
            text.characterSize = .06f;
            text.anchor = TextAnchor.MiddleCenter;
            text.alignment = TextAlignment.Center;
            text.color = new Color(1f,.82f,.15f);

        }
        RefreshDeliveryMarkers();

        var cam = Camera.main;
        if(!cam)
        {
            var go = new GameObject("Main Camera");
            cam = go.AddComponent<Camera>();
            go.tag = "MainCamera";
        }
        cameraTarget = cam.transform;
        cameraTarget.position = new Vector3(0,15,-19);
        cam.fieldOfView = 60;
        cam.nearClipPlane = .1f;
        cam.backgroundColor = new Color(.69f,.83f,.94f);
        cam.allowMSAA = true;
    }
}
