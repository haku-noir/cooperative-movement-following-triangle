using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR;
using UnityEngine.XR.Management;
using CommonUsages = UnityEngine.XR.CommonUsages;

namespace FullBodyFollow
{
    public sealed class HeadView : MonoBehaviour
    {
        public bool mock;
        public Camera headCamera;
        public bool TrackingValid {get;private set;}
        public bool FloorReady {get;private set;}
        public string Status {get;private set;}="Starting";
        private readonly List<XRInputSubsystem> subsystems=new List<XRInputSubsystem>();
        private float pitch,yaw;
        private IEnumerator Start()
        {
            if(mock){TrackingValid=FloorReady=true;Status="Editor mock camera";yield break;}
            var manager=XRGeneralSettings.Instance?.Manager;
            if(manager==null){Status="XR manager missing";yield break;}
            if(manager.activeLoader==null)yield return manager.InitializeLoader();
            if(manager.activeLoader==null){Status="No OpenXR runtime/HMD. Connect Quest Link.";yield break;}
            manager.StartSubsystems();Status="Waiting for Floor tracking";
        }
        private void Update()
        {
            if(mock)
            {
                var mouse=Mouse.current;var keyboard=Keyboard.current;
                if(mouse!=null && mouse.rightButton.isPressed)
                {
                    var delta=mouse.delta.ReadValue();yaw+=delta.x*.12f;pitch=Mathf.Clamp(pitch-delta.y*.12f,-85,85);
                    transform.rotation=Quaternion.Euler(pitch,yaw,0);
                    if(keyboard!=null)
                    {
                        Vector3 move=new Vector3((keyboard.dKey.isPressed?1:0)-(keyboard.aKey.isPressed?1:0),(keyboard.eKey.isPressed?1:0)-(keyboard.qKey.isPressed?1:0),(keyboard.wKey.isPressed?1:0)-(keyboard.sKey.isPressed?1:0));
                        transform.position+=transform.TransformDirection(move)*Time.unscaledDeltaTime;
                    }
                }
                return;
            }
            UpdateTracking();
        }
        public void UpdateTracking()
        {
            if(mock)return;
            subsystems.Clear();SubsystemManager.GetSubsystems(subsystems);FloorReady=false;
            foreach(var subsystem in subsystems)
            {
                if(!subsystem.running)continue;
                if(subsystem.GetTrackingOriginMode()!=TrackingOriginModeFlags.Floor)subsystem.TrySetTrackingOriginMode(TrackingOriginModeFlags.Floor);
                FloorReady|=subsystem.GetTrackingOriginMode()==TrackingOriginModeFlags.Floor;
            }
            var device=InputDevices.GetDeviceAtXRNode(XRNode.CenterEye);
            bool p=device.TryGetFeatureValue(CommonUsages.devicePosition,out Vector3 position);
            bool q=device.TryGetFeatureValue(CommonUsages.deviceRotation,out Quaternion rotation);
            bool tracked=device.TryGetFeatureValue(CommonUsages.isTracked,out bool isTracked)&&isTracked;
            TrackingValid=p&&q&&tracked&&FloorReady;
            if(TrackingValid){transform.localPosition=position;transform.localRotation=rotation;}
            Status=TrackingValid?"OpenXR / Floor / tracked":"Waiting for valid HMD pose and Floor origin";
        }
        /// <summary>
        /// The two eyes' matrices for the frame about to be rendered. On the device these are the stereo camera's own
        /// matrices; in the editor mock they are two viewpoints displaced sideways from the desktop camera.
        /// Call after UpdateTracking so the camera pose is the one used for this frame.
        /// </summary>
        public EyeViews CaptureEyes(float mockEyeSeparation,Matrix4x4 mockProjection)
        {
            if(mock)return EyeMath.Offset(transform.position,transform.rotation,mockEyeSeparation,mockProjection);
            if(!headCamera.stereoEnabled)return default;
            return new EyeViews{valid=true,
                leftView=headCamera.GetStereoViewMatrix(Camera.StereoscopicEye.Left),leftProjection=headCamera.GetStereoProjectionMatrix(Camera.StereoscopicEye.Left),
                rightView=headCamera.GetStereoViewMatrix(Camera.StereoscopicEye.Right),rightProjection=headCamera.GetStereoProjectionMatrix(Camera.StereoscopicEye.Right)};
        }
        private void OnDestroy()
        {
            if(mock)return;var manager=XRGeneralSettings.Instance?.Manager;
            if(manager?.activeLoader!=null){manager.StopSubsystems();manager.DeinitializeLoader();}
        }
    }
}
