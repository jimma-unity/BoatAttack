using System;
using Unity.Cinemachine;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using Random = UnityEngine.Random;

namespace BoatAttack
{
    // Instance is set in OnEnable and cleared in OnDisable; nothing for automatic cleanup to do.
    [NoAutoStaticsCleanup]
    public class ReplayCamera : MonoBehaviour
    {
        public static ReplayCamera Instance;
        private bool _spectatorEnabled;
        private BoatData _focusedBoat;
        private Transform _focusPoint;
        public CinemachineClearShot clearShot;
        private ICinemachineCamera currentCam;
        private float timeSinceCut;

        private void OnEnable()
        {
            Instance = this;
            currentCam = clearShot.LiveChild;
        }

        private void OnDisable()
        {
            if (Instance == this) Instance = null;
        }

        private void LateUpdate()
        {
            if (_spectatorEnabled && _focusedBoat == null)
            {
                SetTarget(0);
            }

            if (timeSinceCut > 3f)
            {
                timeSinceCut = 0;
                clearShot.ResetRandomization();
            }

            if (currentCam != clearShot.LiveChild)
            {
                if (Random.value >= 0.5f) { SetRandomTarget(); }
                currentCam = clearShot.LiveChild;
            }

            timeSinceCut += Time.deltaTime;
        }

        public void EnableSpectatorMode()
        {
            _spectatorEnabled = true;
            SetRandomTarget();
        }

        public void DisableSpectatorMode()
        {
            _spectatorEnabled = false;
        }

        void SetRandomTarget() => SetTarget(Random.Range(0, RaceManager.RaceData.boatCount));

        public void SetTarget(int boatIndex)
        {
            _focusedBoat = RaceManager.RaceData.boats[boatIndex];
            _focusPoint = _focusedBoat.BoatObject.transform;
            SetReplayTarget(_focusPoint);
        }

        private void SetReplayTarget(GameObject go) => SetReplayTarget(go.transform);

        private void SetReplayTarget(Transform target)
        {
            if (!clearShot || !target) return;
            clearShot.Priority = 100;
            clearShot.Follow = clearShot.LookAt = _focusPoint = target;
        }
    }
}
