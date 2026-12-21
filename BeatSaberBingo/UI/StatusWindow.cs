using System;
using System.Collections.Generic;
using System.Reflection;
using BeatSaberBingo.Configuration;
using BeatSaberBingo.Core.Protocol;
using BeatSaberBingo.Core.Rooms;
using BeatSaberBingo.Networking;
using BeatSaberMarkupLanguage;
using BeatSaberMarkupLanguage.Attributes;
using BeatSaberMarkupLanguage.Components;
using BeatSaberMarkupLanguage.FloatingScreen;
using HMUI;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using VRUIControls;

namespace BeatSaberBingo.UI
{
    /// <summary>
    /// A small window near the floor that shows the room's status in the menus while the player is in a room but has
    /// Bingo closed. A press opens Bingo; holding it, or moving the laser while pressed, drags the window.
    /// This object sits at the root of the menu scene and stays active, so the window goes away during songs with the
    /// rest of the menu; only the panel under it is switched on and off.
    /// </summary>
    internal sealed class StatusWindow : MonoBehaviour
    {
        /// <summary>Matches StatusWindow.bsml.</summary>
        private static readonly Vector2 Size = new Vector2(46f, 15f);
        /// <summary>The eyes of a player standing in the middle. The window always faces this point.</summary>
        private static readonly Vector3 Head = new Vector3(0f, 1.6f, 0f);
        private static readonly Color Idle = new Color(0f, 0f, 0f, 0.85f);
        private static readonly Color Hovered = new Color(0.12f, 0.2f, 0.3f, 0.95f);
        private const float LowestHeight = 0.15f, Nearest = 0.8f, Farthest = 6f;

        private BingoClient _client;
        private PluginConfig _config;
        private MainFlowCoordinator _mainFlow;
        private FloatingScreen _screen;
        private StatusWindowGrip _grip;
        private ImageView _background;
        private float _nextText;

#pragma warning disable CS0649 // assigned by BSML
        [UIComponent("panel")] private Backgroundable _panel;
        [UIComponent("headline")] private TextMeshProUGUI _headline;
        [UIComponent("time-row")] private RectTransform _timeRow;
        [UIComponent("time")] private TextMeshProUGUI _time;
#pragma warning restore CS0649

        private Action _open;

        public static StatusWindow Create(BingoClient client, PluginConfig config, MainFlowCoordinator mainFlow, Action open)
        {
            var root = new GameObject("BingoStatusWindow");
            SceneManager.MoveGameObjectToScene(root, mainFlow.gameObject.scene);
            var window = root.AddComponent<StatusWindow>();
            window._client = client;
            window._config = config;
            window._mainFlow = mainFlow;
            window._open = open;
            client.StateChanged += window.OnStateChanged;
            client.RoomChanged += window.OnRoomChanged;
            return window;
        }

        private void OnDestroy()
        {
            if (_client == null) return;
            _client.StateChanged -= OnStateChanged;
            _client.RoomChanged -= OnRoomChanged;
        }

        private void OnStateChanged() => _nextText = 0f;

        private void OnRoomChanged(IReadOnlyList<EventDto> events) => _nextText = 0f;

        private void Update()
        {
            bool show = _config.StatusWindow && _client.Room != null && !IsBlocked();
            if (!show)
            {
                if (_screen != null && _screen.gameObject.activeSelf) _screen.gameObject.SetActive(false);
                return;
            }

            if (_screen == null) Build();
            if (!_screen.gameObject.activeSelf)
            {
                _nextText = 0f;
                _screen.gameObject.SetActive(true);
            }
            if (!_grip.IsDragging) Place(new Vector3(_config.StatusWindowX, _config.StatusWindowY, _config.StatusWindowZ));

            if (Time.unscaledTime < _nextText) return;
            _nextText = Time.unscaledTime + 0.5f;
            Refresh();
        }

        /// <summary>
        /// Whether Bingo is open, or the game's Online mode: there a match can start at any time, and Bingo must not be
        /// on top of it then.
        /// </summary>
        private bool IsBlocked()
        {
            for (FlowCoordinator flow = _mainFlow; flow != null; flow = flow.childFlowCoordinator)
                if (flow is BingoFlowCoordinator || flow is MultiplayerModeSelectionFlowCoordinator) return true;
            return false;
        }

        private void Build()
        {
            _screen = FloatingScreen.CreateFloatingScreen(Size, false, Vector3.zero, Quaternion.identity);
            _screen.name = "BingoStatusScreen";
            _screen.transform.SetParent(transform, true);
            BSMLParser.Instance.Parse(Utilities.GetResourceContent(Assembly.GetExecutingAssembly(), "BeatSaberBingo.UI.StatusWindow.bsml"), _screen.gameObject, this);

            // The whole panel takes the laser, also between and on the texts
            _headline.raycastTarget = _time.raycastTarget = false;
            _background = _panel.Background as ImageView;
            if (_background != null) _background.raycastTarget = true;
            SetHovered(false);

            _grip = _screen.gameObject.AddComponent<StatusWindowGrip>();
            _grip.Pressed = () => _open();
            _grip.Hovered = SetHovered;
            _grip.CanDrag = () => _config.StatusWindowDraggable;
            _grip.Moved = Place;
            _grip.Dropped = Save;
        }

        private void SetHovered(bool hovered)
        {
            if (_background != null) _background.color = hovered ? Hovered : Idle;
        }

        private void Refresh()
        {
            var room = _client.Room;
            bool reconnecting = _client.State == ConnectionState.Reconnecting;
            string time = reconnecting ? null : RoomStatusText.TimeLeft(room.Phase, room.EndsAt, DateTime.UtcNow);
            _headline.text = reconnecting ? "Reconnecting..." : RoomStatusText.Headline(room.Phase, room.Players.Count);
            _time.text = time ?? "";
            _timeRow.gameObject.SetActive(time != null);
        }

        /// <summary>Puts the window at a place, kept above the floor and within reach of the laser, facing the player.</summary>
        private void Place(Vector3 position)
        {
            var fromHead = position - Head;
            if (fromHead.sqrMagnitude < 0.0001f) fromHead = Vector3.forward;
            position = Head + fromHead.normalized * Mathf.Clamp(fromHead.magnitude, Nearest, Farthest);
            position.y = Mathf.Max(position.y, LowestHeight);
            _screen.transform.SetPositionAndRotation(position, Quaternion.LookRotation(position - Head));
        }

        private void Save()
        {
            var position = _screen.transform.position;
            _config.StatusWindowX = position.x;
            _config.StatusWindowY = position.y;
            _config.StatusWindowZ = position.z;
        }
    }

    /// <summary>
    /// Tells a press on the status window from a drag, and follows the laser during a drag.
    /// It must not handle pointer clicks: for anything that does, the game sends the release and the click as soon as
    /// the trigger goes down, so a held trigger can't be seen.
    /// </summary>
    internal sealed class StatusWindowGrip : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IPointerEnterHandler, IPointerExitHandler
    {
        private const float DragAngle = 2f, DragAfterSeconds = 0.4f;
        private const float Nearest = 0.8f, Farthest = 6f, PullSpeed = 2f, Smoothing = 15f;

        public Action Pressed;
        public Action<bool> Hovered;
        public Func<bool> CanDrag;
        public Action<Vector3> Moved;
        public Action Dropped;

        /// <summary>The controller whose trigger went down on the window, until it is released.</summary>
        private VRController _controller;
        private Vector3 _pressDirection;
        private float _pressTime;
        /// <summary>The window's place as seen from the controller.</summary>
        private Vector3 _hold;

        public bool IsDragging { get; private set; }

        public void OnPointerEnter(PointerEventData eventData) => Hovered?.Invoke(true);

        public void OnPointerExit(PointerEventData eventData) => Hovered?.Invoke(false);

        public void OnPointerDown(PointerEventData eventData)
        {
            var events = EventSystem.current;
            var pointer = events != null ? events.GetComponent<VRPointer>() : null;
            _controller = pointer != null ? pointer.lastSelectedVrController : null;
            if (_controller == null) return;
            _pressDirection = _controller.viewAnchorTransform.forward;
            _pressTime = Time.unscaledTime;
            _hold = _controller.viewAnchorTransform.InverseTransformPoint(transform.position);
        }

        public void OnPointerUp(PointerEventData eventData)
        {
            bool pressed = _controller != null && !IsDragging;
            Release();
            // Sliding off the window before letting go cancels, as with any button
            var over = eventData.pointerCurrentRaycast.gameObject;
            if (pressed && over != null && over.transform.IsChildOf(transform)) Pressed?.Invoke();
        }

        private void Update()
        {
            if (_controller == null) return;
            var hand = _controller.viewAnchorTransform;
            if (!IsDragging)
            {
                bool moved = Vector3.Angle(_pressDirection, hand.forward) > DragAngle;
                if (!CanDrag() || (!moved && Time.unscaledTime - _pressTime < DragAfterSeconds)) return;
                IsDragging = true;
            }
            else if (!_controller.active || _controller.triggerValue < 0.1f)
            {
                Release();   // the release never arrives while the game has menu input off
                return;
            }

            // Same direction as the thumbstick has on other mods' floating windows
            float distance = Mathf.Clamp(_hold.magnitude - _controller.thumbstick.y * PullSpeed * Time.unscaledDeltaTime, Nearest, Farthest);
            _hold = _hold.normalized * distance;
            Moved(Vector3.Lerp(transform.position, hand.TransformPoint(_hold), Smoothing * Time.unscaledDeltaTime));
        }

        private void OnDisable()
        {
            Release();
            Hovered?.Invoke(false);
        }

        private void Release()
        {
            _controller = null;
            if (!IsDragging) return;
            IsDragging = false;
            Dropped?.Invoke();
        }
    }
}
