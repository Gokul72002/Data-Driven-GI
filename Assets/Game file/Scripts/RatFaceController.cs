using UnityEngine;

namespace FunGame.Character
{
    public enum RatExpression
    {
        Custom = 0,
        Happy = 1,
        Excited = 2,
        Surprised = 3,
        Shock = 4,
        Laughing = 5,
        Mischievous = 6,
        Sneaky = 7,
        Angry = 8,
        Determined = 9,
        Worried = 10,
        Scared = 11,
        Disgusted = 12,
        Tired = 13
    }

    /// <summary>
    /// Drives the procedural SDF facial expression shader on the rat Head Renderer
    /// via MaterialPropertyBlock (no mesh vertex manipulation).
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Renderer))]
    public class RatFaceController : MonoBehaviour
    {
        [Header("Expression Selection")]
        [SerializeField] private RatExpression expression = RatExpression.Happy;

        [Tooltip("When enabled in Play Mode, smoothly blends between expressions instead of snapping.")]
        [SerializeField] private bool smoothBlendInPlayMode = true;
        [SerializeField, Min(0.1f)] private float blendSpeed = 12f;

        [Header("Eye Look & Auto Blink")]
        [SerializeField] private Vector2 eyeLook = Vector2.zero;
        [SerializeField] private bool enableAutoBlink = true;
        [SerializeField, Range(1f, 8f)] private float blinkInterval = 3.5f;
        [SerializeField, Range(0.05f, 0.4f)] private float blinkDuration = 0.14f;

        private struct FaceState
        {
            public Vector2 eyeLook;
            public float blink, squint, upperLid, eyeScale, pupilScale, eyeTilt;
            public float browHeight, browTilt, browArch, browAsym;
            public float mouthOpen, mouthSmile, mouthWidth, mouthSkew, showTeeth, tongueOut;

            public static FaceState Lerp(FaceState a, FaceState b, float t)
            {
                return new FaceState
                {
                    eyeLook = Vector2.Lerp(a.eyeLook, b.eyeLook, t),
                    blink = Mathf.Lerp(a.blink, b.blink, t),
                    squint = Mathf.Lerp(a.squint, b.squint, t),
                    upperLid = Mathf.Lerp(a.upperLid, b.upperLid, t),
                    eyeScale = Mathf.Lerp(a.eyeScale, b.eyeScale, t),
                    pupilScale = Mathf.Lerp(a.pupilScale, b.pupilScale, t),
                    eyeTilt = Mathf.Lerp(a.eyeTilt, b.eyeTilt, t),
                    browHeight = Mathf.Lerp(a.browHeight, b.browHeight, t),
                    browTilt = Mathf.Lerp(a.browTilt, b.browTilt, t),
                    browArch = Mathf.Lerp(a.browArch, b.browArch, t),
                    browAsym = Mathf.Lerp(a.browAsym, b.browAsym, t),
                    mouthOpen = Mathf.Lerp(a.mouthOpen, b.mouthOpen, t),
                    mouthSmile = Mathf.Lerp(a.mouthSmile, b.mouthSmile, t),
                    mouthWidth = Mathf.Lerp(a.mouthWidth, b.mouthWidth, t),
                    mouthSkew = Mathf.Lerp(a.mouthSkew, b.mouthSkew, t),
                    showTeeth = Mathf.Lerp(a.showTeeth, b.showTeeth, t),
                    tongueOut = Mathf.Lerp(a.tongueOut, b.tongueOut, t)
                };
            }
        }

        private static readonly int ExpressionId = Shader.PropertyToID("_Expression");
        private static readonly int EyeLookId = Shader.PropertyToID("_EyeLook");
        private static readonly int BlinkId = Shader.PropertyToID("_Blink");
        private static readonly int SquintId = Shader.PropertyToID("_Squint");
        private static readonly int UpperLidId = Shader.PropertyToID("_UpperLid");
        private static readonly int EyeScaleId = Shader.PropertyToID("_EyeScale");
        private static readonly int PupilScaleId = Shader.PropertyToID("_PupilScale");
        private static readonly int EyeTiltId = Shader.PropertyToID("_EyeTilt");
        private static readonly int BrowHeightId = Shader.PropertyToID("_BrowHeight");
        private static readonly int BrowTiltId = Shader.PropertyToID("_BrowTilt");
        private static readonly int BrowArchId = Shader.PropertyToID("_BrowArch");
        private static readonly int BrowAsymId = Shader.PropertyToID("_BrowAsymmetry");
        private static readonly int MouthOpenId = Shader.PropertyToID("_MouthOpen");
        private static readonly int MouthSmileId = Shader.PropertyToID("_MouthSmile");
        private static readonly int MouthWidthId = Shader.PropertyToID("_MouthWidth");
        private static readonly int MouthSkewId = Shader.PropertyToID("_MouthSkew");
        private static readonly int ShowTeethId = Shader.PropertyToID("_ShowTeeth");
        private static readonly int TongueOutId = Shader.PropertyToID("_TongueOut");

        private Renderer _renderer;
        private MaterialPropertyBlock _mpb;
        private FaceState _current;
        private bool _initialized;
        private float _blinkTimer;

        public RatExpression Expression
        {
            get => expression;
            set => expression = value;
        }

        public void SetExpression(RatExpression newExpression)
        {
            expression = newExpression;
        }

        public void SetExpression(int expressionIndex)
        {
            expression = (RatExpression)Mathf.Clamp(expressionIndex, 0, (int)RatExpression.Tired);
        }

        public void SetEyeLook(Vector2 look)
        {
            eyeLook = new Vector2(Mathf.Clamp(look.x, -1f, 1f), Mathf.Clamp(look.y, -1f, 1f));
        }

        private void OnEnable()
        {
            _renderer = GetComponent<Renderer>();
            _mpb = new MaterialPropertyBlock();
            _current = GetPreset(expression);
            _initialized = true;
            _blinkTimer = blinkInterval;
            ApplyDirect();
        }

        private void OnDisable()
        {
            if (_renderer != null)
                _renderer.SetPropertyBlock(null);
        }

        private void OnValidate()
        {
            if (_renderer == null) _renderer = GetComponent<Renderer>();
            if (_mpb == null) _mpb = new MaterialPropertyBlock();
            ApplyDirect();
        }

        private void Update()
        {
            if (_renderer == null) return;
            if (_mpb == null) _mpb = new MaterialPropertyBlock();

            if (!Application.isPlaying || !smoothBlendInPlayMode || expression == RatExpression.Custom)
            {
                ApplyDirect();
                return;
            }

            if (!_initialized)
            {
                _current = GetPreset(expression);
                _initialized = true;
            }

            FaceState target = GetPreset(expression);
            _current = FaceState.Lerp(_current, target, 1f - Mathf.Exp(-blendSpeed * Time.deltaTime));

            float autoBlinkValue = 0f;
            if (enableAutoBlink)
            {
                _blinkTimer -= Time.deltaTime;
                if (_blinkTimer <= 0f)
                {
                    float elapsed = -_blinkTimer;
                    if (elapsed < blinkDuration)
                    {
                        float half = blinkDuration * 0.5f;
                        autoBlinkValue = elapsed < half ? (elapsed / half) : (1f - (elapsed - half) / half);
                    }
                    else
                    {
                        _blinkTimer = blinkInterval * Random.Range(0.75f, 1.3f);
                    }
                }
            }

            _renderer.GetPropertyBlock(_mpb);
            _mpb.SetFloat(ExpressionId, 0f); // Drive blended parameters in shader
            _mpb.SetVector(EyeLookId, new Vector4(
                Mathf.Clamp(_current.eyeLook.x + eyeLook.x, -1f, 1f),
                Mathf.Clamp(_current.eyeLook.y + eyeLook.y, -1f, 1f), 0f, 0f));
            _mpb.SetFloat(BlinkId, Mathf.Clamp01(Mathf.Max(_current.blink, autoBlinkValue)));
            _mpb.SetFloat(SquintId, _current.squint);
            _mpb.SetFloat(UpperLidId, _current.upperLid);
            _mpb.SetFloat(EyeScaleId, _current.eyeScale);
            _mpb.SetFloat(PupilScaleId, _current.pupilScale);
            _mpb.SetFloat(EyeTiltId, _current.eyeTilt);
            _mpb.SetFloat(BrowHeightId, _current.browHeight);
            _mpb.SetFloat(BrowTiltId, _current.browTilt);
            _mpb.SetFloat(BrowArchId, _current.browArch);
            _mpb.SetFloat(BrowAsymId, _current.browAsym);
            _mpb.SetFloat(MouthOpenId, _current.mouthOpen);
            _mpb.SetFloat(MouthSmileId, _current.mouthSmile);
            _mpb.SetFloat(MouthWidthId, _current.mouthWidth);
            _mpb.SetFloat(MouthSkewId, _current.mouthSkew);
            _mpb.SetFloat(ShowTeethId, _current.showTeeth);
            _mpb.SetFloat(TongueOutId, _current.tongueOut);
            _renderer.SetPropertyBlock(_mpb);
        }

        private void ApplyDirect()
        {
            if (_renderer == null || _mpb == null) return;
            _renderer.GetPropertyBlock(_mpb);
            if (expression == RatExpression.Custom)
            {
                _renderer.SetPropertyBlock(null);
                return;
            }
            _mpb.Clear();
            _mpb.SetFloat(ExpressionId, (float)expression);
            _renderer.SetPropertyBlock(_mpb);
        }

        private static FaceState GetPreset(RatExpression expr)
        {
            FaceState f = new FaceState
            {
                eyeLook = Vector2.zero,
                eyeScale = 1f,
                pupilScale = 1f,
                browHeight = 0.1f,
                browArch = 0.4f,
                mouthOpen = 0.75f,
                mouthSmile = 0.85f,
                mouthWidth = 1.05f,
                showTeeth = 1f
            };

            switch (expr)
            {
                case RatExpression.Happy:
                    f.squint = 0.18f; f.browHeight = 0.2f; f.browArch = 0.55f;
                    f.mouthOpen = 0.72f; f.mouthSmile = 0.90f; f.mouthWidth = 1.05f;
                    break;
                case RatExpression.Excited:
                    f.eyeScale = 1.15f; f.pupilScale = 1.15f; f.browHeight = 0.55f; f.browArch = 0.75f;
                    f.mouthOpen = 0.95f; f.mouthSmile = 1f; f.mouthWidth = 1.18f;
                    break;
                case RatExpression.Surprised:
                    f.eyeScale = 1.22f; f.pupilScale = 0.65f; f.browHeight = 0.80f; f.browTilt = -0.25f; f.browArch = 0.85f;
                    f.mouthOpen = 0.65f; f.mouthSmile = 0f; f.mouthWidth = 0.45f; f.showTeeth = 0.25f;
                    break;
                case RatExpression.Shock:
                    f.eyeScale = 1.32f; f.pupilScale = 0.40f; f.browHeight = 0.95f; f.browTilt = -0.35f; f.browArch = 0.95f;
                    f.mouthOpen = 1f; f.mouthSmile = -0.25f; f.mouthWidth = 0.68f; f.showTeeth = 0.85f;
                    break;
                case RatExpression.Laughing:
                    f.blink = 0.98f; f.squint = 0.65f; f.browHeight = 0.45f; f.browArch = 0.75f;
                    f.mouthOpen = 0.95f; f.mouthSmile = 1f; f.mouthWidth = 1.22f;
                    break;
                case RatExpression.Mischievous:
                    f.eyeLook = new Vector2(0.45f, 0.1f); f.upperLid = 0.32f; f.squint = 0.25f; f.eyeTilt = 0.55f;
                    f.browHeight = -0.15f; f.browTilt = 0.75f; f.browArch = 0.3f; f.browAsym = 0.65f;
                    f.mouthOpen = 0.35f; f.mouthSmile = 0.70f; f.mouthWidth = 0.95f; f.mouthSkew = 0.65f; f.showTeeth = 0.9f;
                    break;
                case RatExpression.Sneaky:
                    f.eyeLook = new Vector2(-0.55f, 0f); f.upperLid = 0.48f; f.squint = 0.42f; f.eyeTilt = 0.25f;
                    f.browHeight = -0.20f; f.browTilt = 0.30f; f.browArch = 0.25f; f.browAsym = -0.70f;
                    f.mouthOpen = 0.04f; f.mouthSmile = 0.65f; f.mouthWidth = 0.92f; f.mouthSkew = 0.75f; f.showTeeth = 0f;
                    break;
                case RatExpression.Angry:
                    f.upperLid = 0.35f; f.squint = 0.20f; f.eyeTilt = 0.90f; f.pupilScale = 0.80f;
                    f.browHeight = -0.55f; f.browTilt = 1f; f.browArch = -0.25f;
                    f.mouthOpen = 0.55f; f.mouthSmile = -0.75f; f.mouthWidth = 0.95f;
                    break;
                case RatExpression.Determined:
                    f.upperLid = 0.22f; f.squint = 0.25f; f.eyeTilt = 0.65f;
                    f.browHeight = -0.35f; f.browTilt = 0.75f; f.browArch = 0.1f;
                    f.mouthOpen = 0.32f; f.mouthSmile = -0.20f; f.mouthWidth = 0.88f;
                    break;
                case RatExpression.Worried:
                    f.eyeLook = new Vector2(0f, 0.2f); f.upperLid = 0.18f; f.eyeTilt = -0.75f; f.pupilScale = 0.85f;
                    f.browHeight = 0.25f; f.browTilt = -0.95f; f.browArch = 0.45f;
                    f.mouthOpen = 0.35f; f.mouthSmile = -0.65f; f.mouthWidth = 0.72f; f.showTeeth = 0.5f;
                    break;
                case RatExpression.Scared:
                    f.eyeScale = 1.25f; f.pupilScale = 0.42f; f.eyeTilt = -0.55f;
                    f.browHeight = 0.70f; f.browTilt = -0.90f; f.browArch = 0.65f;
                    f.mouthOpen = 0.85f; f.mouthSmile = -0.85f; f.mouthWidth = 0.85f; f.showTeeth = 0.95f;
                    break;
                case RatExpression.Disgusted:
                    f.upperLid = 0.40f; f.squint = 0.48f; f.eyeTilt = 0.60f;
                    f.browHeight = -0.40f; f.browTilt = 0.85f; f.browArch = -0.15f;
                    f.mouthOpen = 0.65f; f.mouthSmile = -0.60f; f.mouthWidth = 0.82f; f.mouthSkew = -0.30f; f.showTeeth = 0.65f; f.tongueOut = 1f;
                    break;
                case RatExpression.Tired:
                    f.eyeLook = new Vector2(0f, -0.35f); f.upperLid = 0.65f; f.squint = 0.18f; f.eyeTilt = -0.35f;
                    f.browHeight = -0.15f; f.browTilt = -0.45f; f.browArch = 0.20f;
                    f.mouthOpen = 0.15f; f.mouthSmile = -0.45f; f.mouthWidth = 0.62f; f.showTeeth = 0f;
                    break;
            }
            return f;
        }
    }
}
