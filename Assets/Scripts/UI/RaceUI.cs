using System;
using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.SceneManagement;

namespace BoatAttack.UI
{
    public class RaceUI : MonoBehaviour
    {
        private Boat _boat;
        public TextMeshProUGUI lapCounter;
        public TextMeshProUGUI positionNumber;
        public TextMeshProUGUI timeTotal;
        public TextMeshProUGUI timeLap;
        public TextMeshProUGUI speedText;
        public TextMeshProUGUI speedFormatText;

        public RectTransform map;
        public GameObject gameplayUi;
        public GameObject raceStat;
        public GameObject matchEnd;

        [Header("Assets")]
        public AssetReference playerMarker;
        public AssetReference playerMapMarker;
        public AssetReference raceStatsPlayer;

        private int _playerIndex;
        private int _totalLaps;
        private int _totalPlayers;
        private float _timeOffset;
        private float _smoothedSpeed;
        private float _smoothSpeedVel;
        private AppSettings.SpeedFormat _speedFormat;
        private RaceStatsPlayer[] _raceStats;

        private void OnEnable()
        {
            RaceManager.raceStarted += SetGameplayUi;
        }

        private void OnDestroy()
        {
            RaceManager.raceStarted -= SetGameplayUi;
        }

        public void Setup(int player)
        {
            _playerIndex = player;
            _boat = RaceManager.RaceData.boats[_playerIndex].Boat;
            _totalLaps = RaceManager.GetLapCount();
            _totalPlayers = RaceManager.RaceData.boatCount;
            _timeOffset = Time.time;
            // Totals may have changed: make the next updates redraw.
            _shownLap = _shownPlace = _shownSpeed = int.MinValue;
            _shownTotalMs = _shownLapMs = long.MinValue;

            switch (AppSettings.Instance.speedFormat)
            {
                case AppSettings.SpeedFormat._Kph:
                    _speedFormat = AppSettings.SpeedFormat._Kph;
                    speedFormatText.text = "kph";
                    break;
                case AppSettings.SpeedFormat._Mph:
                    _speedFormat = AppSettings.SpeedFormat._Mph;
                    speedFormatText.text = "mph";
                    break;
            }

            StartCoroutine(SetupPlayerMarkers(player));
            StartCoroutine(SetupPlayerMapMarkers());
            StartCoroutine(CreateGameStats());
        }

        public void Disable()
        {
            gameObject.SetActive(false);
        }

        public void SetGameplayUi(bool enable)
        {
            if (enable)
            {
                foreach (var stat in _raceStats)
                {
                    stat.UpdateStats();
                }
            }
            gameplayUi.SetActive(enable);
        }

        public void SetGameStats(bool enable)
        {
            raceStat.SetActive(enable);
        }

        public void MatchEnd()
        {
            matchEnd.SetActive(true);
            SetGameStats(true);
            SetGameplayUi(false);
        }

        private IEnumerator CreateGameStats()
        {
            _raceStats = new RaceStatsPlayer[RaceManager.RaceData.boatCount];
            for(var i = 0; i < RaceManager.RaceData.boatCount; i++)
            {
                var raceStatLoading = raceStatsPlayer.InstantiateAsync(raceStat.transform);
                yield return raceStatLoading;
                raceStatLoading.Result.name += RaceManager.RaceData.boats[i].boatName;
                raceStatLoading.Result.TryGetComponent(out _raceStats[i]);
                _raceStats[i].Setup(RaceManager.RaceData.boats[i].Boat);
            }
        }

        private IEnumerator SetupPlayerMarkers(int player)
        {
            for (int i = 0; i < RaceManager.RaceData.boatCount; i++)
            {
                if (i == player) continue;

                var markerLoading = playerMarker.InstantiateAsync(gameplayUi.transform);
                yield return markerLoading; // wait for marker to load

                markerLoading.Result.name += RaceManager.RaceData.boats[i].boatName;
                if (markerLoading.Result.TryGetComponent<PlayerMarker>(out var pm))
                    pm.Setup(RaceManager.RaceData.boats[i]);
            }
        }

        private IEnumerator SetupPlayerMapMarkers()
        {
            for (int i = 0; i < RaceManager.RaceData.boatCount; i++)
            {
                var boatData = RaceManager.RaceData.boats[i];
                var mapMarkerLoading = playerMapMarker.InstantiateAsync(map);
                yield return mapMarkerLoading; // wait for marker to load

                if (mapMarkerLoading.Result.TryGetComponent<PlayerMapMarker>(out var pm))
                    pm.Setup(boatData);
            }
        }

        // These are called every frame from Boat.Update. Only touch the text when the shown value changes,
        // and use TMP's numeric SetText, which formats without allocating a string.
        private int _shownLap = int.MinValue;
        private int _shownPlace = int.MinValue;
        private int _shownSpeed = int.MinValue;

        public void UpdateLapCounter(int lap)
        {
            if (lap == _shownLap) return;
            _shownLap = lap;
            lapCounter.SetText("{0}/{1}", lap, _totalLaps);
        }

        public void UpdatePlaceCounter(int place)
        {
            if (place == _shownPlace) return;
            _shownPlace = place;
            positionNumber.SetText("{0}/{1}", place, _totalPlayers);
        }

        public void UpdateSpeed(float velocity)
        {
            var speed = 0f;

            switch (_speedFormat)
            {
                case AppSettings.SpeedFormat._Kph:
                    speed = velocity * 3.6f;
                    break;
                case AppSettings.SpeedFormat._Mph:
                    speed = velocity * 2.23694f;
                    break;
            }

            _smoothedSpeed = speed;
            //_smoothedSpeed = Mathf.SmoothDamp(_smoothedSpeed, speed, ref _smoothSpeedVel, 1f);

            // Same as ToString("000"): rounded half away from zero, at least three digits.
            var shown = (int)Math.Round(_smoothedSpeed, MidpointRounding.AwayFromZero);
            if (shown == _shownSpeed) return;
            _shownSpeed = shown;
            speedText.SetText("{0:000}", shown);
        }

        public void FinishMatch()
        {
            RaceManager.UnloadRace();
        }
        
        public void RestartMatch()
        {
            RaceManager.RestartRace();
        }

        private long _shownTotalMs = long.MinValue;
        private long _shownLapMs = long.MinValue;

        public void LateUpdate()
        {
            var rawTime = RaceManager.RaceTime;
            SetRaceTime(timeTotal, "time {0:00}:{1:00}.{2:000}", rawTime, ref _shownTotalMs);

            var l = (_boat.SplitTimes.Count > 0) ? rawTime - _boat.SplitTimes[_boat.LapCount - 1] : 0f;
            SetRaceTime(timeLap, "lap {0:00}:{1:00}.{2:000}", l, ref _shownLapMs);
        }

        // Shows the same time as FormatRaceTime, without allocating and only when the millisecond value changes.
        // format gets minutes, seconds and milliseconds as whole numbers; TMP drops decimals that are zero, so
        // a single {0:00.000} for the seconds would change width.
        private static void SetRaceTime(TMP_Text text, string format, float seconds, ref long shownMs)
        {
            var t = TimeSpan.FromSeconds(seconds);
            var ms = t.Ticks / TimeSpan.TicksPerMillisecond;
            if (ms == shownMs) return;
            shownMs = ms;

            text.SetText(format, t.Minutes, t.Seconds, t.Milliseconds);
        }

        public static string FormatRaceTime(float seconds)
        {
            var t = TimeSpan.FromSeconds(seconds);
            return $"{t.Minutes:D2}:{t.Seconds:D2}.{t.Milliseconds:D3}";
        }

        public static string OrdinalNumber(int num)
        {
            var number = num.ToString();
            if (number.EndsWith("11")) return $"{number}th";
            if (number.EndsWith("12")) return $"{number}th";
            if (number.EndsWith("13")) return $"{number}th";
            if (number.EndsWith("1")) return $"{number}st";
            if (number.EndsWith("2")) return $"{number}nd";
            if (number.EndsWith("3")) return $"{number}rd";
            return $"{number}th";
        }

        public static float BestLapFromSplitTimes(List<float> splits)
        {
            // ignore 0 as it's the beginning of the race
            if (splits.Count <= 1) return 0;
            var fastestLap = Mathf.Infinity;

            for (var i = 1; i < splits.Count; i++)
            {
                var lap = splits[i] - splits[i - 1];
                fastestLap = lap < fastestLap ? lap : fastestLap;
            }
            return fastestLap;
        }
    }
}
