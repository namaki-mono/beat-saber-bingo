using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace BeatSaberBingo.UI
{
    /// <summary>
    /// Confetti in the winning team's color (DESIGN 8.1): two bursts shoot up beside the board, then flutter down and
    /// fade, again every now and then. It sits behind the board and draws before it, so it never covers a tile.
    /// Everything is in the board's canvas units.
    /// </summary>
    internal sealed class WinConfetti : MonoBehaviour
    {
        /// <summary>Seconds between bursts, picked at random in this range.</summary>
        private const float ShortestWait = 10f, LongestWait = 15f;
        /// <summary>Pieces per side in a burst, and the seconds they live.</summary>
        private const int Pieces = 30;
        private const float ShortestLife = 4f, LongestLife = 5.5f;
        /// <summary>Where the bursts start: out from the middle (between the board and the side screens), below it, and behind the board.</summary>
        private const float Aside = 55f, Below = 35f, Behind = 12f;
        /// <summary>Launch speeds in units a second: up, out to each side, and nearer or farther; then the speed a piece falls at.</summary>
        private const float SlowestLaunch = 100f, FastestLaunch = 170f, Sideways = 32f, Depth = 10f, FallSpeed = 13f;
        /// <summary>How quickly the launch dies out, over a piece's life: higher is sooner.</summary>
        private const float Slowdown = 9f;

        private static Material _material;

        private ParticleSystem _left, _right;
        private float _wait;

        public static WinConfetti Create(Transform parent, int layer)
        {
            var go = new GameObject("WinConfetti") { layer = layer };
            go.transform.SetParent(parent, false);
            var confetti = go.AddComponent<WinConfetti>();
            confetti._left = confetti.AddCannon(-1f);
            confetti._right = confetti.AddCannon(1f);
            return confetti;
        }

        /// <summary>
        /// Called every frame: bursts now and then in this color, or stops and clears without one. While
        /// <paramref name="hold"/> is true, no new burst starts.
        /// </summary>
        public void Run(Color? color, bool hold)
        {
            if (!color.HasValue)
            {
                Clear();
                return;
            }
            _wait -= Time.unscaledDeltaTime;
            if (_wait > 0f || hold) return;
            _wait = Random.Range(ShortestWait, LongestWait);
            Burst(_left, color.Value);
            Burst(_right, color.Value);
        }

        private void OnDisable() => Clear();

        /// <summary>Removes the pieces; the next burst then comes at once.</summary>
        private void Clear()
        {
            _wait = 0f;
            if (_left != null) _left.Clear();
            if (_right != null) _right.Clear();
        }

        private static void Burst(ParticleSystem cannon, Color color)
        {
            var canvas = cannon.GetComponentInParent<Canvas>();
            if (canvas != null)
            {
                var renderer = cannon.GetComponent<ParticleSystemRenderer>();
                renderer.sortingLayerID = canvas.sortingLayerID;
                renderer.sortingOrder = canvas.sortingOrder - 1;   // behind the board
            }
            var main = cannon.main;
            main.startColor = new ParticleSystem.MinMaxGradient(Color.Lerp(color, Color.black, 0.25f), Color.Lerp(color, Color.white, 0.4f));
            cannon.Emit(Pieces);
        }

        /// <summary>A particle system on the left (-1) or right (1) that only emits when told to.</summary>
        private ParticleSystem AddCannon(float side)
        {
            var go = new GameObject("Cannon") { layer = gameObject.layer };
            go.SetActive(false);   // until it is set up
            go.transform.SetParent(transform, false);
            go.transform.localPosition = new Vector3(side * Aside, -Below, Behind);
            var system = go.AddComponent<ParticleSystem>();

            var main = system.main;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.scalingMode = ParticleSystemScalingMode.Hierarchy;
            main.useUnscaledTime = true;
            main.maxParticles = 3 * Pieces;
            main.startLifetime = new ParticleSystem.MinMaxCurve(ShortestLife, LongestLife);
            main.startSpeed = 0f;   // the velocity curves below do all the moving
            main.startSize3D = true;
            main.startSizeX = new ParticleSystem.MinMaxCurve(1.9f, 2.7f);
            main.startSizeY = new ParticleSystem.MinMaxCurve(1.2f, 1.7f);
            main.startSizeZ = 1f;
            main.startRotation3D = true;
            main.startRotationX = main.startRotationY = main.startRotationZ = new ParticleSystem.MinMaxCurve(0f, 2f * Mathf.PI);

            var emission = system.emission;
            emission.enabled = false;

            var shape = system.shape;
            shape.shapeType = ParticleSystemShapeType.Sphere;
            shape.radius = 1.5f;

            // A fast start that dies out into a slow, even fall. As curves, since the particle system's own drag did
            // nothing here (checked in game: pieces flew over the logo).
            var velocity = system.velocityOverLifetime;
            velocity.enabled = true;
            velocity.space = ParticleSystemSimulationSpace.Local;
            velocity.x = Launch(-Sideways, Sideways, 0f);
            velocity.y = Launch(SlowestLaunch, FastestLaunch, -FallSpeed);
            velocity.z = Launch(-Depth, Depth, 0f);

            var flutter = system.noise;
            flutter.enabled = true;
            flutter.strength = 4f;
            flutter.frequency = 0.06f;

            var tumble = system.rotationOverLifetime;
            tumble.enabled = true;
            tumble.separateAxes = true;
            tumble.x = tumble.y = new ParticleSystem.MinMaxCurve(-4f, 4f);
            tumble.z = new ParticleSystem.MinMaxCurve(-1.5f, 1.5f);

            var fade = system.colorOverLifetime;
            fade.enabled = true;
            var gradient = new Gradient();
            gradient.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 0.65f), new GradientAlphaKey(0f, 1f) });
            fade.color = gradient;

            var renderer = go.GetComponent<ParticleSystemRenderer>();
            renderer.renderMode = ParticleSystemRenderMode.Billboard;
            renderer.alignment = ParticleSystemRenderSpace.Local;   // so pieces turn away from the player as they tumble
            renderer.sharedMaterial = FlatMaterial();

            go.SetActive(true);
            return system;
        }

        /// <summary>A speed over a piece's life: from somewhere between two launch speeds, easing into a final one.</summary>
        private static ParticleSystem.MinMaxCurve Launch(float slowest, float fastest, float final) =>
            new ParticleSystem.MinMaxCurve(FastestLaunch, Ease(slowest, final), Ease(fastest, final));

        /// <summary>Speeds as parts of <see cref="FastestLaunch"/>, since particle curves expect values from -1 to 1.</summary>
        private static AnimationCurve Ease(float start, float final)
        {
            const int steps = 12;
            return new AnimationCurve(Enumerable.Range(0, steps + 1).Select(i =>
            {
                float time = (float)i / steps;
                float launch = (start - final) * Mathf.Exp(-Slowdown * time);
                float slope = -Slowdown * launch / FastestLaunch;
                return new Keyframe(time, (launch + final) / FastestLaunch, slope, slope);
            }).ToArray());
        }

        /// <summary>
        /// Unity's plain UI shader, writing color only: the alpha it would leave on screen is what blooms, which washed
        /// the team color out. BSML's NoGlowMat draws nothing on particles (both checked in game).
        /// </summary>
        private static Material FlatMaterial()
        {
            if (_material != null) return _material;
            _material = new Material(Shader.Find("UI/Default")) { name = "BeatSaberBingo_Confetti" };
            _material.SetFloat("_ColorMask", (float)(ColorWriteMask.Red | ColorWriteMask.Green | ColorWriteMask.Blue));
            _material.SetFloat("unity_GUIZTestMode", (float)CompareFunction.LessEqual);   // canvases set this for themselves
            return _material;
        }
    }
}
