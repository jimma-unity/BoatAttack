using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.SceneManagement;
using BoatAttack.UI;
using UnityEngine.Playables;
using Random = UnityEngine.Random;
using Unity.Scripting.LifecycleManagement;

namespace BoatAttack
{
    // All statics are reset in RuntimeInitializeOnLoad, which also unhooks sceneLoaded and re-finds Instance.
    [NoAutoStaticsCleanup]
    public class RaceManager : MonoBehaviour
    {
        
        #region Enums
        [Serializable]
        public enum GameType
        {
            Singleplayer = 0,
            LocalMultiplayer = 1,
            Multiplayer = 2,
            Spectator = 3,
            Benchmark = 4
        }

        [Serializable]
        public enum RaceType
        {
            Race,
            PointToPoint,
            TimeTrial
        }

        [Serializable]
        public enum RaceStatus
        {
            PreRace,
            Race,
            PostRace
        }

        private enum ResetMode
        {
            ResetBoatData,
            KeepBoatData,
        }

        [Serializable]
        public class Race
        {
            //Race options
            public GameType game;
            public RaceType type;
            public int boatCount = 4; // currently hardcoded to 4

            //Level options
            public string level;
            public int laps = 3;
            public bool reversed;

            //Competitors
            public List<BoatData> boats;
        }
               
        #endregion

        public static RaceManager Instance;
        [NonSerialized] public static bool RaceStarted;
        [NonSerialized] public static Race RaceData;
        [NonSerialized] public static RaceStatus RaceState;
        public Race demoRaceData = new();
        [NonSerialized] public static float RaceTime;

        public static Action<bool> raceStarted;

        [Header("Assets")] public AssetReference[] boats;
        public AssetReference raceUiPrefab;
        public AssetReference raceUiTouchPrefab;
        
        [RuntimeInitializeOnLoadMethod]
        private static void RuntimeInitializeOnLoad()
        {
            // Reset first: these must not carry over between Play mode sessions even if no RaceManager is in the scene.
            SceneManager.sceneLoaded -= Setup;
            RaceStarted = false;
            RaceData = null;
            RaceState = RaceStatus.PreRace;
            RaceTime = 0;
            raceStarted = null;

            RaceManager[] found = FindObjectsByType<RaceManager>();
            Debug.Assert(found.Length <= 1); // Should be at most one.
            Instance = found.Length > 0 ? found[0] : null;
        }
        
        public static void BoatFinished(int player)
        {
            switch (RaceData.game)
            {
                case GameType.Singleplayer:
                    if (player == 0)
                    {
                        var raceUi = RaceData.boats[0].Boat.RaceUi;
                        raceUi.MatchEnd();
                        ReplayCamera.Instance.EnableSpectatorMode();
                        RaceState = RaceStatus.PostRace;
                    }
                    break;
                case GameType.LocalMultiplayer:
                    break;
                case GameType.Multiplayer:
                    break;
                case GameType.Spectator:
                    break;
                case GameType.Benchmark:
                    break;
                default:
                    throw new ArgumentOutOfRangeException();
            }
        }
        
        private void Awake()
        {
            if(Debug.isDebugBuild)
                Debug.Log("RaceManager Loaded");
        }

        private void Reset(ResetMode mode = ResetMode.ResetBoatData)
        {
            RaceStarted = false;
            RaceState = RaceStatus.PreRace;
            if (mode == ResetMode.ResetBoatData)
                RaceData.boats.Clear();
            RaceTime = 0f;
            raceStarted = null;
        }

        public static void Setup(Scene scene, LoadSceneMode mode)
        {
            Instance.StartCoroutine(SetupRace());
        }
        
        private void OnDisable()
        {
            SceneManager.sceneLoaded -= Setup;
        }

        public static IEnumerator SetupRace()
        {
            if(RaceData == null) RaceData = Instance.demoRaceData; // make sure we have the data, otherwise default to demo data
            while (WaypointGroup.Instance == null) // TODO need to re-write whole game loading/race setup logic as it is dirty
            {
                yield return null;
            }
            WaypointGroup.Instance.Setup(RaceData.reversed); // setup waypoints
            yield return Instance.StartCoroutine(CreateBoats()); // spawn boats;

            switch (RaceData.game)
            {
                case GameType.Singleplayer:
                    yield return Instance.StartCoroutine(CreatePlayerUi(0));
                    SetupCamera(0); // setup camera for player 1
                    break;
                case GameType.LocalMultiplayer:
                    break;
                case GameType.Multiplayer:
                    break;
                case GameType.Spectator:
                    ReplayCamera.Instance.EnableSpectatorMode();
                    break;
                case GameType.Benchmark:
                    break;
                default:
                    throw new ArgumentOutOfRangeException();
            }
            
            Instance.StartCoroutine(BeginRace());
        }
        
        public static void SetGameType(GameType gameType)
        {
            RaceData = new Race {game = gameType,
                boats = new List<BoatData>(),
                boatCount = 4,
                laps = 3,
                type = RaceType.Race
            };

            Debug.Log($"Game type set to:{RaceData.game}");
            switch (RaceData.game)
            {
                case GameType.Singleplayer:
                    var b = new BoatData();
                    b.human = true; // single player is human
                    RaceData.boats.Add(b); // add player boat
                    GenerateRandomBoats(RaceData.boatCount - 1); // add random AI
                    break;
                case GameType.Spectator:
                    GenerateRandomBoats(RaceData.boatCount);
                    break;
                case GameType.LocalMultiplayer:
                    Debug.LogError("Not Implemented");
                    break;
                case GameType.Multiplayer:
                    Debug.LogError("Not Implemented");
                    break;
                case GameType.Benchmark:
                    Debug.LogError("Not Implemented");
                    break;
                default:
                    throw new ArgumentOutOfRangeException();
            }
        }

        public static void SetLevel(int levelIndex)
        {
            RaceData.level = ConstantData.GetLevelName(levelIndex);
            Debug.Log($"Level set to:{levelIndex} with path:{RaceData.level}");
        }

        enum CameraType
        {
            PlayersOnly,
            All
        }

        static void EnableCameras(CameraType type)
        {
            foreach (var b in RaceData.boats)
                b.Boat.cam.enabled = type == CameraType.All ? true : b.human; 
        }

        /// <summary>
        /// Triggered to begin the race
        /// </summary>
        /// <returns></returns>
        private static IEnumerator BeginRace()
        {
            RaceState = RaceStatus.PreRace;
            var introCams = GameObject.FindWithTag("introCameras");
            introCams.TryGetComponent<PlayableDirector>(out var introDirector);

            if (introDirector)
            {
                // RaceManager survives scene loads, so this coroutine can outlive the level: if the level is
                // unloaded during the intro, the director is destroyed and this race must not carry on.
                while (introDirector && introDirector.state == PlayState.Playing)
                {
                    yield return null;
                }
                if (!introDirector)
                    yield break;
                introCams.SetActive(false);
            }

            EnableCameras(CameraType.PlayersOnly);

            yield return new WaitForSeconds(3f); // countdown 3..2..1..
            
            RaceStarted = true;
            raceStarted?.Invoke(RaceStarted);
            RaceState = RaceStatus.Race;
            
            SceneManager.sceneLoaded -= Setup;
        }

        /// <summary>
        /// Triggered when the race has finished
        /// </summary>
        private static void EndRace()
        {
            RaceStarted = false;
            switch (RaceData.game)
            {
                case GameType.Spectator:
                    UnloadRace();
                    break;
                case GameType.Singleplayer:
                    SetupCamera(0, true);
                    EnableCameras(CameraType.All);
                    break;
                case GameType.LocalMultiplayer:
                    break;
                case GameType.Multiplayer:
                    break;
                case GameType.Benchmark:
                    break;
                default:
                    throw new ArgumentOutOfRangeException();
            }
        }
        
        private void LateUpdate()
        {
            if (!RaceStarted) return;

            var racing = 0;
            for (var i = 0; i < RaceData.boatCount; i++)
            {
                var boat = RaceData.boats[i].Boat;
                if (boat.MatchComplete) continue; // finished boats keep their place

                racing++;
                boat.Place = GetPlace(i);
            }

            if (racing == 0)
            {
                EndRace(); // can clear the boat list, so stop here
                return;
            }

            RaceTime += Time.deltaTime;
        }

        // 1 + the number of boats ahead. On a tie, the boat later in the list counts as ahead.
        private static int GetPlace(int index)
        {
            var progress = GetProgress(index);
            var place = 1;
            for (var i = 0; i < RaceData.boatCount; i++)
            {
                if (i == index) continue;
                var other = GetProgress(i);
                if (other > progress || (other == progress && i > index)) place++;
            }
            return place;
        }

        // Laps completed plus the fraction of the current one; finished boats are ahead of everyone still racing.
        private static float GetProgress(int index)
        {
            var boat = RaceData.boats[index].Boat;
            return boat.MatchComplete ? Mathf.Infinity : boat.LapPercentage + boat.LapCount;
        }

        #region Utilities

        public static void LoadGame()
        {
            AppSettings.LoadScene(RaceData.level);
            SceneManager.sceneLoaded += Setup;
        }

        private static void UnloadRaceInternal(ResetMode mode = ResetMode.ResetBoatData)
        {
            ReplayCamera.Instance.DisableSpectatorMode();
            Debug.Log("Unloading Race");
            if(Instance.raceUiPrefab != null && Instance.raceUiPrefab.IsValid())
            {
                Instance.raceUiPrefab.ReleaseAsset();
            }
            Instance.Reset(mode);
        }

        public static void UnloadRace()
        {
            UnloadRaceInternal();
            AppSettings.LoadScene(0);
        }
        
        public static void RestartRace()
        {
            UnloadRaceInternal(ResetMode.KeepBoatData); // Do not clear when we restart race as data is populated by Main Menu
            LoadGame();
        }
        
        public static void SetHull(int player, int hull) => RaceData.boats[player].boatPrefab = Instance.boats[hull];
        
        private static IEnumerator CreateBoats()
        {
            for (int i = 0; i < RaceData.boatCount; i++)
            {
                var boat = RaceData.boats[i]; // boat to setup

                // Load prefab
                var startingTransform = WaypointGroup.Instance.StartingPositions[i];
                var startingPosition = startingTransform.GetPosition();
                var startingRotation = Quaternion.LookRotation(startingTransform.GetColumn(2));
                AsyncOperationHandle<GameObject> boatLoading = Addressables.InstantiateAsync(boat.boatPrefab, startingPosition, startingRotation);

                yield return boatLoading; // wait for boat asset to load

                boatLoading.Result.name = boat.boatName; // set the name of the boat
                boatLoading.Result.TryGetComponent<Boat>(out var boatController);
                boat.SetController(boatLoading.Result, boatController);
                boatController.Setup(i + 1, boat.human, boat.livery);
            }

        }
        
        private static void GenerateRandomBoats(int count, bool ai = true)
        {
            for (var i = 0; i < count; i++)
            {
                var boat = new BoatData();
                Random.InitState(ConstantData.SeedNow+i);
                boat.boatName = ConstantData.AiNames[Random.Range(0, ConstantData.AiNames.Length)];
                BoatLivery livery = new BoatLivery
                {
                    primaryColor = ConstantData.GetRandomPaletteColor,
                    trimColor = ConstantData.GetRandomPaletteColor
                };
                boat.livery = livery;
                boat.boatPrefab = Instance.boats[Random.Range(0, Instance.boats.Length)];

                if (ai)
                    boat.human = false;

                RaceData.boats.Add(boat);
            }
        }

        private static IEnumerator CreatePlayerUi(int player)
        {
            var touch = Input.touchSupported && Input.multiTouchEnabled &&
                        (Application.platform == RuntimePlatform.Android ||
                         Application.platform == RuntimePlatform.IPhonePlayer);
            var uiAsset = touch ? Instance.raceUiTouchPrefab : Instance.raceUiPrefab;
            var uiLoading = uiAsset.InstantiateAsync();
            yield return uiLoading;
            if (uiLoading.Result.TryGetComponent(out RaceUI uiComponent))
            {
                var boatData = RaceData.boats[player];
                boatData.Boat.RaceUi = uiComponent;
                uiComponent.Setup(player);
            }
        }

        private static void SetupCamera(int player, bool remove = false)
        {
            // Setup race camera
            if(remove)
                AppSettings.MainCamera.cullingMask &= ~(1 << LayerMask.NameToLayer($"Player{player + 1}")); // TODO - this needs more work for when adding splitscreen.
            else
                AppSettings.MainCamera.cullingMask |= 1 << LayerMask.NameToLayer($"Player{player + 1}"); // TODO - this needs more work for when adding splitscreen.
        }
        
        public static int GetLapCount()
        {
            if (RaceData != null && RaceData.type == RaceType.Race)
            {
                return RaceData.laps;
            }
            return -1;
        }
        
        #endregion
    }
}
