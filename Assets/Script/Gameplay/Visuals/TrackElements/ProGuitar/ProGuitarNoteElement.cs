using System.Collections.Generic;
using TMPro;
using UnityEngine;
using YARG.Core.Chart;
using YARG.Gameplay.Player;
using YARG.Themes;

namespace YARG.Gameplay.Visuals
{
    /// <summary>
    /// A single Pro Guitar note: a standing card carrying its fret number, placed by the player's layout.
    /// </summary>
    public sealed class ProGuitarNoteElement : NoteElement<ProGuitarNote, ProGuitarPlayer>
    {
        private const float MISSED_LUMINANCE = 0.3f;

        // Bodies brighter than this get dark text so the number stays readable
        private const float DARK_TEXT_LUMINANCE = 0.6f;
        private const float TEXT_OUTLINE_WIDTH = 0.2f;

        // The number is drawn larger than the card (it is the important part) and slightly in front of it
        private const float TEXT_WIDTH_OVERFLOW = 1.3f;
        private const float TEXT_HEIGHT_OVERFLOW = 1.8f;
        private const float TEXT_POP_OUT = 0.02f;

        // Cards are dimmed a little so the number stands out against them
        private const float CARD_DIM = 0.85f;

        // Higher strings sit slightly further away so overlapping cards have a stable draw order
        private const float STRING_DEPTH_STEP = 0.012f;

        // How many chords ahead to look for the note a slide lands on
        private const int SLIDE_TARGET_SEARCH_DEPTH = 4;

        private static readonly Color MissedColor = new(MISSED_LUMINANCE, MISSED_LUMINANCE, MISSED_LUMINANCE, 1f);
        private static readonly Color MutedColor  = new(0.45f, 0.45f, 0.45f, 1f);
        private static readonly Color GhostColor  = new(0.35f, 0.35f, 0.4f, 1f);

        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int ColorId     = Shader.PropertyToID("_Color");
        private static readonly int BaseMapId   = Shader.PropertyToID("_BaseMap");

        [Space]
        [SerializeField]
        private Transform _card;
        [SerializeField]
        private Transform _body;
        [SerializeField]
        private MeshRenderer _bodyRenderer;
        [SerializeField]
        private Transform _harmonicCap;
        [SerializeField]
        private TextMeshPro _fretText;
        [SerializeField]
        private SustainLine _sustainLine;
        [SerializeField]
        private Transform _slideLine;
        [SerializeField]
        private MeshRenderer _slideLineRenderer;

        [Space]
        [SerializeField]
        private float _cardHeight = 0.14f;
        [SerializeField]
        private float _cardThickness = 0.03f;
        [SerializeField]
        private float _harmonicCapHeight = 0.025f;
        [SerializeField]
        private float _slideLineThickness = 0.02f;

        [Space]
        [SerializeField]
        private Material _openNoteMaterial;
        [SerializeField]
        private float _openNoteHeight = 0.05f;
        [SerializeField]
        private float _openNoteAlpha = 0.45f;

        private Material _cardMaterial;

        private MaterialPropertyBlock _propertyBlock;

        private ProGuitarNote _slideTarget;

        // Make sure to remove it later if it has a sustain
        protected override float RemovePointOffset => (float) NoteRef.TimeLength * Player.NoteSpeed;

        public override void SetThemeModels(
            Dictionary<ThemeNoteType, GameObject> models,
            Dictionary<ThemeNoteType, GameObject> starPowerModels)
        {
            // Pro Guitar notes are drawn by this element directly rather than from themed models
            CreateNoteGroupArrays(0);
        }

        protected override void InitializeElement()
        {
            base.InitializeElement();

            _propertyBlock ??= new MaterialPropertyBlock();
            _cardMaterial ??= _bodyRenderer.sharedMaterial;

            var layout = Player.Layout;

            _card.gameObject.SetActive(true);
            _card.localRotation = Quaternion.Euler(layout.TextTilt, 0f, 0f);
            _card.localPosition = new Vector3(0f, 0f, NoteRef.String * STRING_DEPTH_STEP);

            float width = layout.GetNoteWidth(NoteRef);
            float height = _cardHeight;
            if (NoteRef.IsOpen)
            {
                // Open strings span the whole window, so keep them low and see-through
                // to avoid hiding chords behind them
                height = _openNoteHeight;
            }
            else if (NoteRef.IsGhost)
            {
                height *= 0.6f;
            }

            _bodyRenderer.sharedMaterial = NoteRef.IsOpen && _openNoteMaterial != null
                ? _openNoteMaterial
                : _cardMaterial;

            _body.localScale = new Vector3(width, height, _cardThickness);
            _body.localPosition = new Vector3(0f, height / 2f, 0f);

            // Harmonics get a white cap along the top edge of the card
            bool isHarmonic = NoteRef.IsHarmonic || NoteRef.IsPinchHarmonic;
            _harmonicCap.gameObject.SetActive(isHarmonic);
            if (isHarmonic)
            {
                _harmonicCap.localScale = new Vector3(width, _harmonicCapHeight, _cardThickness * 1.1f);
                _harmonicCap.localPosition = new Vector3(0f, height - _harmonicCapHeight / 2f, 0f);
            }

            // The whole highway is stretched horizontally, so undo that for the text and size it to the card
            float widthScale = layout.HighwayWidthScale;
            var textTransform = _fretText.rectTransform;
            textTransform.localScale = new Vector3(1f / widthScale, 1f, 1f);
            // The number keeps its full size even on thin open-string bars
            textTransform.localPosition = new Vector3(0f, height / 2f, -_cardThickness - TEXT_POP_OUT);
            textTransform.sizeDelta = new Vector2(width * widthScale * TEXT_WIDTH_OVERFLOW, _cardHeight * TEXT_HEIGHT_OVERFLOW);

            _fretText.text = BuildLabel(NoteRef);
            _fretText.outlineWidth = TEXT_OUTLINE_WIDTH;

            _slideTarget = NoteRef.IsSlide ? FindSlideTarget(NoteRef) : null;
            _slideLine.gameObject.SetActive(_slideTarget != null);

            UpdatePosition();

            if (NoteRef.IsSustain)
            {
                _sustainLine.gameObject.SetActive(true);

                float len = (float) NoteRef.TimeLength * Player.NoteSpeed;
                _sustainLine.Initialize(len);
            }
            else
            {
                _sustainLine.gameObject.SetActive(false);
            }

            UpdateColor();
        }

        private static string BuildLabel(ProGuitarNote note)
        {
            string label = note.IsMuted ? "X" : note.Fret.ToString();

            if (note.IsBend)
            {
                label += "^";
            }

            if (note.IsHopo)
            {
                label = $"<i>{label}</i>";
            }
            else if (note.IsTap)
            {
                label = $"<u>{label}</u>";
            }

            return label;
        }

        /// <summary>
        /// The next note on the same string, which is where a slide ends up.
        /// </summary>
        private static ProGuitarNote FindSlideTarget(ProGuitarNote note)
        {
            var chord = note.ParentOrSelf.NextNote;
            for (int i = 0; i < SLIDE_TARGET_SEARCH_DEPTH && chord != null; i++)
            {
                foreach (var candidate in chord.AllNotes)
                {
                    if (candidate.String == note.String)
                    {
                        return candidate;
                    }
                }

                chord = chord.NextNote;
            }

            return null;
        }

        public void UpdatePosition()
        {
            var t = transform;
            var position = t.localPosition;
            position.x = Player.Layout.GetNoteX(NoteRef);
            position.y = Player.Layout.GetNoteY(NoteRef);
            t.localPosition = position;

            if (_slideTarget != null)
            {
                UpdateSlideLine();
            }
        }

        private void UpdateSlideLine()
        {
            // Both ends move with the fret window, so re-aim the line every frame
            float dx = Player.Layout.GetNoteX(_slideTarget) - Player.Layout.GetNoteX(NoteRef);
            float dz = (float) (_slideTarget.Time - NoteRef.Time) * Player.NoteSpeed;
            float length = Mathf.Sqrt(dx * dx + dz * dz);

            _slideLine.localPosition = new Vector3(dx / 2f, _slideLineThickness / 2f, dz / 2f);
            _slideLine.localRotation = Quaternion.Euler(0f, Mathf.Atan2(dx, dz) * Mathf.Rad2Deg, 0f);
            _slideLine.localScale = new Vector3(_slideLineThickness, _slideLineThickness, length);
        }

        public override void HitNote()
        {
            base.HitNote();

            if (NoteRef.IsSustain)
            {
                HideNotes();
            }
            else
            {
                ParentPool.Return(this);
            }
        }

        public override void MissNote()
        {
            base.MissNote();

            UpdateColor();
        }

        protected override void UpdateElement()
        {
            base.UpdateElement();

            UpdatePosition();

            if (NoteRef.IsSustain)
            {
                _sustainLine.UpdateSustainLine();
            }
        }

        protected override void OnNoteStateChanged()
        {
            base.OnNoteStateChanged();

            UpdateColor();
        }

        protected override bool CalcStarPowerVisible()
        {
            // Notes never change color for star power; that only confuses reading the tab
            return false;
        }

        public override void OnStarPowerUpdated()
        {
        }

        protected override void HideNotes()
        {
            _card.gameObject.SetActive(false);
            _slideLine.gameObject.SetActive(false);
        }

        private void UpdateColor()
        {
            var stringColor = Player.Layout.GetStringColor(NoteRef.String);

            var color = stringColor * CARD_DIM;
            color.a = 1f;

            if (NoteRef.IsMuted)
            {
                color = MutedColor;
            }

            if (NoteRef.IsGhost)
            {
                color = GhostColor;
            }

            if (NoteRef.WasMissed)
            {
                color = MissedColor;
            }

            if (NoteRef.IsOpen)
            {
                color.a = _openNoteAlpha;
            }

            SetRendererColor(_bodyRenderer, color);
            SetRendererColor(_slideLineRenderer, NoteRef.WasMissed ? MissedColor : stringColor);

            // Pick whichever of white or black reads best against the card
            float luminance = 0.299f * color.r + 0.587f * color.g + 0.114f * color.b;
            bool darkText = luminance > DARK_TEXT_LUMINANCE;
            var textColor = darkText ? Color.black : Color.white;
            if (NoteRef.WasMissed)
            {
                textColor = new Color(0.6f, 0.6f, 0.6f, 1f);
            }

            _fretText.color = textColor;
            _fretText.outlineColor = darkText ? new Color32(255, 255, 255, 160) : new Color32(0, 0, 0, 255);

            if (!NoteRef.IsSustain) return;

            _sustainLine.SetState(SustainState, stringColor);
        }

        private void SetRendererColor(MeshRenderer renderer, Color color)
        {
            if (renderer == null)
            {
                return;
            }

            renderer.GetPropertyBlock(_propertyBlock);
            // The transparent material carries a gradient texture; cards want a flat color
            _propertyBlock.SetTexture(BaseMapId, Texture2D.whiteTexture);
            _propertyBlock.SetColor(BaseColorId, color);
            _propertyBlock.SetColor(ColorId, color);
            renderer.SetPropertyBlock(_propertyBlock);
        }

        protected override void HideElement()
        {
            HideNotes();

            _sustainLine.gameObject.SetActive(false);
        }
    }
}
