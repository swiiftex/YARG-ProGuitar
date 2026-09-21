using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using YARG.Core;
using YARG.Core.Chart;
using YARG.Core.Logging;
using YARG.Gameplay.Player;

namespace YARG.Gameplay.Visuals
{
    /// <summary>
    /// Rocksmith-style Pro Guitar layout: the track width is a sliding window of frets, each string
    /// is a horizontal line at its own height, and notes are standing cards carrying their fret number.
    /// </summary>
    public class ProGuitarRocksmithLayout : ProGuitarHighwayLayout
    {
        public const int MAX_FRET = 22;

        private const double SHIFT_DURATION = 0.3;

        // The window shifts this long before the first note that needs it
        private const double SHIFT_LEAD_TIME = 1.0;

        // When a shift is needed, notes this far ahead are considered when choosing the new window
        private const double SHIFT_LOOKAHEAD = 4.0;

        // Arrows are shown for shifts at least this many frets long
        private const int INDICATOR_MIN_DISTANCE = 5;
        private const int INDICATOR_BEATLINES_BEFORE = 4;

        private const float HIT_FLASH_DURATION = 0.15f;
        private const float LABEL_Z_OFFSET = -0.35f;
        private const float INLAY_Z_OFFSET = -0.5f;
        private const float DOUBLE_INLAY_SPACING = 0.045f;
        private const float LINE_Y = 0.002f;

        private static readonly HashSet<int> InlayFrets = new() { 3, 5, 7, 9, 12, 15, 17, 19, 21 };

        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int ColorId     = Shader.PropertyToID("_Color");
        private static readonly int BaseMapId   = Shader.PropertyToID("_BaseMap");

        public struct WindowShift
        {
            public double Time;
            public int    StartFret;
        }

        [Header("Highway")]
        [SerializeField]
        private float _highwayWidthScale = 1.5f;
        [SerializeField]
        private float _textTilt = 25f;
        [SerializeField]
        private float _strikelineOffset = -0.35f;

        [Header("Fret Window")]
        [SerializeField]
        private int _visibleFretCount = 12;

        [Header("Strings")]
        [SerializeField]
        private float _stringBaseHeight = 0.02f;
        [SerializeField]
        private float _stringSpacing = 0.14f;
        [SerializeField]
        private float _stringThickness = 0.012f;
        [SerializeField]
        private Color[] _stringColors =
        {
            new(0.90f, 0.15f, 0.15f), // Low E
            new(0.95f, 0.80f, 0.10f), // A
            new(0.20f, 0.45f, 0.95f), // D
            new(0.95f, 0.50f, 0.10f), // G
            new(0.20f, 0.80f, 0.30f), // B
            new(0.70f, 0.30f, 0.90f), // High E
        };
        [SerializeField]
        private Color _stringHitColor = Color.white;

        [Header("Frets")]
        [SerializeField]
        private float _fretLineWidth = 0.012f;
        [SerializeField]
        private Color _fretLineColor = new(1f, 1f, 1f, 0.18f);
        [SerializeField]
        private Color _inlayFretLineColor = new(1f, 1f, 1f, 0.45f);
        [SerializeField]
        private Color _fretLabelColor = new(1f, 1f, 1f, 0.7f);
        [SerializeField]
        private Color _inlayFretLabelColor = Color.white;
        [SerializeField]
        private float _fretLabelHeight = 0.06f;
        [SerializeField]
        private float _fretLabelSize = 1.0f;
        [SerializeField]
        private float _fretLabelOutline = 0f;
        [SerializeField]
        private float _inlayDotSize = 0.035f;
        [SerializeField]
        private Color _inlayDotColor = new(0.92f, 0.9f, 0.8f, 0.9f);

        [Header("References")]
        [SerializeField]
        private Material _lineMaterial;
        [SerializeField]
        private TextMeshPro _fretLabelTemplate;

        public override int LaneCount => _visibleFretCount;

        public override float HighwayWidthScale => Mathf.Max(1f, _highwayWidthScale);

        public override float TextTilt => _textTilt;

        public override float StrikelineOffset => _strikelineOffset;

        public override float CurrentXOffset => _currentOffset;

        public IReadOnlyList<WindowShift> Shifts => _shifts;

        private readonly List<WindowShift> _shifts = new();
        private int _shiftIndex;

        private int   _maxStartFret;
        private float _laneWidth;
        private float _highwayLength;

        private float  _previousStart;
        private float  _targetStart;
        private float  _currentStart;
        private float  _currentOffset;
        private bool   _isShifting;
        private double _shiftStartTime;
        private double _shiftEndTime;

        private bool _visualsDirty = true;

        private readonly List<MeshRenderer> _stringRenderers = new();
        private readonly float[]            _stringFlash     = new float[ProGuitarNote.STRING_COUNT];
        private readonly bool[]             _stringHeld      = new bool[ProGuitarNote.STRING_COUNT];

        // Index 0 is the line to the left of fret 1, index MAX_FRET is the line to the right of fret 22
        private readonly List<Transform>    _fretLines  = new();
        private readonly List<TextMeshPro>  _fretLabels = new();

        // Fretboard inlay dots under the labels: one per marker fret, two on the octave
        private readonly List<(int Fret, Transform Dot, float XOffset)> _inlayDots = new();

        private MaterialPropertyBlock _propertyBlock;

        private float LeftyMultiplier => Player.Player.Profile.LeftyFlip ? -1f : 1f;

        public override void Initialize(ProGuitarPlayer player)
        {
            base.Initialize(player);

            _propertyBlock = new MaterialPropertyBlock();

            _visibleFretCount = Mathf.Clamp(_visibleFretCount, 4, MAX_FRET);
            _maxStartFret = Math.Max(1, MAX_FRET - _visibleFretCount + 1);
            _laneWidth = TrackPlayer.TRACK_WIDTH / _visibleFretCount;
            _highwayLength = player.ZeroFadePosition - TrackPlayer.STRIKE_LINE_POS + 1f;

            SnapTo(1);

            BuildStrings();
            BuildFrets();
            _visualsDirty = true;
        }

        public override void SetChart(InstrumentDifficulty<ProGuitarNote> chart)
        {
            _shifts.Clear();
            _shiftIndex = 0;

            var notes = chart.Notes;
            var handPositions = chart.RangeShiftEvents;

            int current = -1;
            int handIndex = 0;
            RangeShift activeHand = null;

            for (int i = 0; i < notes.Count; i++)
            {
                var note = notes[i];

                while (handIndex < handPositions.Count && handPositions[handIndex].Time <= note.Time)
                {
                    activeHand = handPositions[handIndex];
                    handIndex++;
                }

                int highest = note.GetHighestFret();
                if (highest == 0)
                {
                    // Open strings are shown regardless of the window
                    continue;
                }

                int lowest = note.GetLowestFrettedFret();

                // Nothing to do while the chord fits in the current window
                if (current > 0 && lowest >= current && highest <= current + _visibleFretCount - 1)
                {
                    continue;
                }

                // Look ahead so the new window covers the phrase that is coming, not just this note
                int phraseLowest = lowest;
                int phraseHighest = highest;
                for (int j = i + 1; j < notes.Count && notes[j].Time <= note.Time + SHIFT_LOOKAHEAD; j++)
                {
                    int nextHighest = notes[j].GetHighestFret();
                    if (nextHighest == 0)
                    {
                        continue;
                    }

                    phraseLowest = Math.Min(phraseLowest, notes[j].GetLowestFrettedFret());
                    phraseHighest = Math.Max(phraseHighest, nextHighest);
                }

                int start;
                if (phraseHighest - phraseLowest + 1 <= _visibleFretCount)
                {
                    if (activeHand != null && phraseLowest >= activeHand.Range &&
                        phraseHighest <= activeHand.Range + _visibleFretCount - 1)
                    {
                        // The charted hand position covers the phrase, so respect it
                        start = activeHand.Range;
                    }
                    else
                    {
                        // Center the phrase in the window
                        start = phraseLowest - (_visibleFretCount - (phraseHighest - phraseLowest + 1)) / 2;
                    }
                }
                else if (highest - lowest + 1 <= _visibleFretCount)
                {
                    // The phrase is too wide; at least center the chord that triggered the shift
                    start = lowest - (_visibleFretCount - (highest - lowest + 1)) / 2;
                }
                else
                {
                    start = lowest;
                }

                start = Math.Clamp(start, 1, _maxStartFret);
                if (start == current)
                {
                    continue;
                }

                double time = current < 0 ? double.NegativeInfinity : note.Time - SHIFT_LEAD_TIME;
                if (_shifts.Count > 0 && time < _shifts[^1].Time + SHIFT_DURATION)
                {
                    time = _shifts[^1].Time + SHIFT_DURATION;
                }

                _shifts.Add(new WindowShift
                {
                    Time = time,
                    StartFret = start,
                });

                current = start;
            }

            YargLogger.LogFormatDebug("Pro Guitar layout: {0} window shifts, {1} hand positions", _shifts.Count, handPositions.Count);
        }

        public override List<ProGuitarShiftIndicator> GetShiftIndicators(IReadOnlyList<Beatline> beatlines)
        {
            var indicators = new List<ProGuitarShiftIndicator>();

            var strongBeatlines = new List<Beatline>();
            foreach (var beatline in beatlines)
            {
                if (beatline.Type is BeatlineType.Measure or BeatlineType.Strong)
                {
                    strongBeatlines.Add(beatline);
                }
            }

            int beatlineIndex = 0;
            for (int i = 1; i < _shifts.Count; i++)
            {
                var shift = _shifts[i];
                int distance = shift.StartFret - _shifts[i - 1].StartFret;
                if (Math.Abs(distance) < INDICATOR_MIN_DISTANCE)
                {
                    continue;
                }

                // Since the shifts are in order, keep walking forward through the beatlines
                for (; beatlineIndex < strongBeatlines.Count; beatlineIndex++)
                {
                    if (strongBeatlines[beatlineIndex].Time > shift.Time)
                    {
                        break;
                    }
                }

                // Moving up the neck slides the notes to the left, so the new notes arrive on the right
                bool leftSide = distance < 0;

                for (int j = INDICATOR_BEATLINES_BEFORE; j >= 1; j--)
                {
                    int realIndex = beatlineIndex - j;
                    if (realIndex < 0)
                    {
                        continue;
                    }

                    indicators.Add(new ProGuitarShiftIndicator
                    {
                        Time = strongBeatlines[realIndex].Time,
                        LeftSide = leftSide,
                    });
                }
            }

            return indicators;
        }

        public override void ResetLayout(double time)
        {
            _isShifting = false;
            _shiftIndex = 0;

            int start = 1;
            while (_shiftIndex < _shifts.Count && _shifts[_shiftIndex].Time <= time)
            {
                start = _shifts[_shiftIndex].StartFret;
                _shiftIndex++;
            }

            SnapTo(start);

            for (int i = 0; i < ProGuitarNote.STRING_COUNT; i++)
            {
                _stringFlash[i] = 0f;
                _stringHeld[i] = false;
            }

            _visualsDirty = true;
        }

        public override void UpdateLayout(double visualTime)
        {
            while (_shiftIndex < _shifts.Count && _shifts[_shiftIndex].Time <= visualTime)
            {
                BeginShift(_shifts[_shiftIndex]);
                _shiftIndex++;
            }

            if (_isShifting)
            {
                float percent = (float) YargMath.InverseLerpD(_shiftStartTime, _shiftEndTime, visualTime);

                // Shifts that started before the current time (seeking, practice restarts) complete immediately
                if (visualTime < _shiftStartTime || percent >= 1f)
                {
                    _isShifting = false;
                    _currentStart = _targetStart;
                }
                else
                {
                    _currentStart = Mathf.SmoothStep(_previousStart, _targetStart, percent);
                }

                _currentOffset = CalculateOffset(_currentStart);
                _visualsDirty = true;
            }

            if (_visualsDirty)
            {
                UpdateFretVisuals();
                _visualsDirty = false;
            }

            UpdateStringVisuals();
        }

        public override float GetNoteBaseX(ProGuitarNote note)
        {
            if (note.IsOpen)
            {
                // Open strings span the whole window, so keep them centered on the track
                return 0f;
            }

            return GetAbsoluteFretX(note.Fret) * LeftyMultiplier;
        }

        public override float GetNoteX(ProGuitarNote note)
        {
            if (note.IsOpen)
            {
                return 0f;
            }

            return (GetAbsoluteFretX(note.Fret) + _currentOffset) * LeftyMultiplier;
        }

        public override float GetNoteY(ProGuitarNote note)
        {
            return GetStringY(note.String);
        }

        public override float GetNoteWidth(ProGuitarNote note)
        {
            return note.IsOpen ? TrackPlayer.TRACK_WIDTH * 0.96f : _laneWidth * 0.88f;
        }

        public override Color GetStringColor(int stringIndex)
        {
            if (_stringColors == null || _stringColors.Length == 0)
            {
                return Color.white;
            }

            return _stringColors[Mathf.Clamp(stringIndex, 0, _stringColors.Length - 1)];
        }

        public override void OnNoteHit(ProGuitarNote note)
        {
            foreach (var child in note.AllNotes)
            {
                _stringFlash[child.String] = HIT_FLASH_DURATION;
            }
        }

        public override void OnSustainStateChanged(ProGuitarNote note, bool held)
        {
            foreach (var child in note.AllNotes)
            {
                if (note.IsDisjoint && child != note)
                {
                    continue;
                }

                _stringHeld[child.String] = held;
            }
        }

        private float GetStringY(int stringIndex)
        {
            // "Flipped tab" puts the low E string on top, the way Rocksmith shows it
            if (Player.Player.Profile.ProGuitarFlippedTab)
            {
                stringIndex = ProGuitarNote.STRING_COUNT - 1 - stringIndex;
            }

            return _stringBaseHeight + stringIndex * _stringSpacing;
        }

        private float GetAbsoluteFretX(int fret)
        {
            return (fret - 1) * _laneWidth;
        }

        private float CalculateOffset(float startFret)
        {
            return -(startFret - 1) * _laneWidth - TrackPlayer.TRACK_WIDTH / 2f + _laneWidth / 2f;
        }

        private void SnapTo(int startFret)
        {
            _previousStart = _targetStart = _currentStart = startFret;
            _currentOffset = CalculateOffset(_currentStart);
        }

        private void BeginShift(in WindowShift shift)
        {
            _previousStart = _currentStart;
            _targetStart = shift.StartFret;
            _shiftStartTime = shift.Time;
            _shiftEndTime = shift.Time + SHIFT_DURATION;
            _isShifting = true;
        }

        private void BuildStrings()
        {
            _stringRenderers.Clear();

            for (int i = 0; i < ProGuitarNote.STRING_COUNT; i++)
            {
                var line = CreateLine($"String {i + 1}");
                line.transform.localPosition = new Vector3(0f, GetStringY(i), 0f);
                line.transform.localScale = new Vector3(TrackPlayer.TRACK_WIDTH, _stringThickness, _stringThickness);

                var renderer = line.GetComponent<MeshRenderer>();
                SetColor(renderer, GetStringColor(i));
                _stringRenderers.Add(renderer);
            }
        }

        private void BuildFrets()
        {
            _fretLines.Clear();
            _fretLabels.Clear();
            _inlayDots.Clear();

            BuildInlayDots();

            for (int fret = 0; fret <= MAX_FRET; fret++)
            {
                var line = CreateLine($"Fret Line {fret}");
                line.transform.localScale = new Vector3(_fretLineWidth, 0.004f, _highwayLength);

                var renderer = line.GetComponent<MeshRenderer>();
                SetColor(renderer, InlayFrets.Contains(fret) ? _inlayFretLineColor : _fretLineColor);

                _fretLines.Add(line.transform);
            }

            if (_fretLabelTemplate == null)
            {
                YargLogger.LogWarning("Pro Guitar layout has no fret label template; fret numbers will not be shown.");
                return;
            }

            _fretLabelTemplate.gameObject.SetActive(false);

            // The whole highway is stretched horizontally, so undo that for text
            var labelScale = new Vector3(1f / HighwayWidthScale, 1f, 1f);
            var labelRotation = Quaternion.Euler(TextTilt, 0f, 0f);

            for (int fret = 1; fret <= MAX_FRET; fret++)
            {
                var label = Instantiate(_fretLabelTemplate, transform);
                label.name = $"Fret Label {fret}";
                label.text = fret.ToString();
                label.color = InlayFrets.Contains(fret) ? _inlayFretLabelColor : _fretLabelColor;
                label.fontSize = _fretLabelSize;
                label.outlineWidth = _fretLabelOutline;
                label.outlineColor = Color.black;
                label.transform.localScale = labelScale;
                label.transform.localRotation = labelRotation;
                label.gameObject.SetActive(true);

                _fretLabels.Add(label);
            }
        }

        private void BuildInlayDots()
        {
            // The highway is stretched horizontally, so squash the dots back into circles
            var dotScale = new Vector3(_inlayDotSize / HighwayWidthScale, _inlayDotSize * 0.4f, _inlayDotSize);

            foreach (int fret in InlayFrets)
            {
                // Octave frets get the classic double dot
                int count = fret % 12 == 0 ? 2 : 1;
                for (int i = 0; i < count; i++)
                {
                    var dot = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                    dot.name = $"Inlay {fret}" + (count > 1 ? $" {i + 1}" : string.Empty);

                    var collider = dot.GetComponent<Collider>();
                    if (collider != null)
                    {
                        Destroy(collider);
                    }

                    dot.transform.SetParent(transform, false);
                    dot.transform.localScale = dotScale;
                    dot.layer = gameObject.layer;

                    var renderer = dot.GetComponent<MeshRenderer>();
                    renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    renderer.receiveShadows = false;
                    if (_lineMaterial != null)
                    {
                        renderer.sharedMaterial = _lineMaterial;
                    }
                    SetColor(renderer, _inlayDotColor);

                    float xOffset = count > 1 ? (i == 0 ? -DOUBLE_INLAY_SPACING : DOUBLE_INLAY_SPACING) : 0f;
                    _inlayDots.Add((fret, dot.transform, xOffset));
                }
            }
        }

        private GameObject CreateLine(string lineName)
        {
            var line = GameObject.CreatePrimitive(PrimitiveType.Cube);
            line.name = lineName;

            var collider = line.GetComponent<Collider>();
            if (collider != null)
            {
                Destroy(collider);
            }

            line.transform.SetParent(transform, false);
            line.layer = gameObject.layer;

            var renderer = line.GetComponent<MeshRenderer>();
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            if (_lineMaterial != null)
            {
                renderer.sharedMaterial = _lineMaterial;
            }

            return line;
        }

        private void SetColor(MeshRenderer renderer, Color color)
        {
            renderer.GetPropertyBlock(_propertyBlock);
            // The shared line material carries a gradient texture; lines want a flat color
            _propertyBlock.SetTexture(BaseMapId, Texture2D.whiteTexture);
            _propertyBlock.SetColor(BaseColorId, color);
            _propertyBlock.SetColor(ColorId, color);
            renderer.SetPropertyBlock(_propertyBlock);
        }

        private void UpdateFretVisuals()
        {
            float lefty = LeftyMultiplier;
            float visibleLimit = TrackPlayer.TRACK_WIDTH / 2f + _laneWidth * 0.05f;

            for (int i = 0; i < _fretLines.Count; i++)
            {
                // Line i sits on the left edge of fret i + 1
                float x = GetAbsoluteFretX(i + 1) - _laneWidth / 2f + _currentOffset;
                bool visible = Mathf.Abs(x) <= visibleLimit;

                var line = _fretLines[i];
                line.gameObject.SetActive(visible);
                if (visible)
                {
                    line.localPosition = new Vector3(x * lefty, LINE_Y, _highwayLength / 2f);
                }
            }

            for (int i = 0; i < _fretLabels.Count; i++)
            {
                float x = GetAbsoluteFretX(i + 1) + _currentOffset;
                bool visible = Mathf.Abs(x) <= visibleLimit;

                var label = _fretLabels[i];
                label.gameObject.SetActive(visible);
                if (visible)
                {
                    label.transform.localPosition = new Vector3(x * lefty, _fretLabelHeight, LABEL_Z_OFFSET);
                }
            }

            foreach (var (fret, dot, xOffset) in _inlayDots)
            {
                float x = GetAbsoluteFretX(fret) + _currentOffset;
                bool visible = Mathf.Abs(x) <= visibleLimit;

                dot.gameObject.SetActive(visible);
                if (visible)
                {
                    dot.localPosition = new Vector3((x + xOffset) * lefty, _inlayDotSize * 0.2f, INLAY_Z_OFFSET);
                }
            }
        }

        private void UpdateStringVisuals()
        {
            for (int i = 0; i < _stringRenderers.Count; i++)
            {
                if (_stringFlash[i] > 0f)
                {
                    _stringFlash[i] -= Time.deltaTime;
                }

                float flash = _stringHeld[i] ? 1f : Mathf.Clamp01(_stringFlash[i] / HIT_FLASH_DURATION);
                var color = Color.Lerp(GetStringColor(i), _stringHitColor, flash * 0.8f);
                SetColor(_stringRenderers[i], color);
            }
        }
    }
}
