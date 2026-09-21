using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using YARG.Core;
using YARG.Core.Audio;
using YARG.Core.Chart;
using YARG.Core.Engine;
using YARG.Core.Engine.Guitar;
using YARG.Core.Engine.ProGuitar;
using YARG.Core.Engine.ProGuitar.Engines;
using YARG.Core.Input;
using YARG.Core.Logging;
using YARG.Core.Replays;
using YARG.Gameplay.HUD;
using YARG.Gameplay.Visuals;
using YARG.Helpers.Extensions;
using YARG.Player;

namespace YARG.Gameplay.Player
{
    /// <summary>
    /// Pro Guitar / Pro Bass highway.
    /// </summary>
    /// <remarks>
    /// This mode is display-only: there is no input detection, the engine auto-plays the chart so the
    /// part can be followed on a real instrument alongside the other players. Because of that, scores
    /// from this player are never treated as valid high scores.
    /// The note arrangement is delegated to a <see cref="ProGuitarHighwayLayout"/> so that other
    /// highway styles can be added as separate visual prefabs.
    /// </remarks>
    public class ProGuitarPlayer : TrackPlayer<ProGuitarEngine, ProGuitarNote>
    {
        private static float[] GuitarStarMultiplierThresholds => new[]
        {
            0.21f, 0.46f, 0.77f, 1.85f, 3.08f, 4.52f
        };

        private static float[] BassStarMultiplierThresholds => new[]
        {
            0.21f, 0.50f, 0.90f, 2.77f, 4.62f, 6.78f
        };

        [Header("Pro Guitar Specific")]
        [SerializeField]
        private ProGuitarHighwayLayout _layout;
        [SerializeField]
        private Pool _shiftIndicatorPool;

        public ProGuitarHighwayLayout Layout => _layout;

        private List<ProGuitarShiftIndicator> _shiftIndicators = new();
        private int _shiftIndicatorIndex;

        public GuitarEngineParameters EngineParams { get; private set; }

        protected override float[] StarMultiplierThresholds { get; set; } = GuitarStarMultiplierThresholds;

        // There are no gameplay inputs to resend
        public override bool ShouldUpdateInputsOnResume => false;

        private SongStem _stem;

        public override void Initialize(int index, YargPlayer player, SongChart chart, TrackView trackView,
            StemMixer mixer, int? currentHighScore)
        {
            _stem = player.Profile.CurrentInstrument.ToSongStems().First();
            if (_stem == SongStem.Bass && mixer[SongStem.Bass] == null)
            {
                _stem = SongStem.Rhythm;
            }

            base.Initialize(index, player, chart, trackView, mixer, currentHighScore);

            // Auto-played, so never a real score
            player.IsScoreValid = false;
        }

        protected override InstrumentDifficulty<ProGuitarNote> GetNotes(SongChart chart)
        {
            var track = chart.GetProGuitarTrack(Player.Profile.CurrentInstrument).Clone();
            return track.GetDifficulty(Player.Profile.CurrentDifficulty);
        }

        protected override ProGuitarEngine CreateEngine()
        {
            bool isBass = Player.Profile.CurrentInstrument is Instrument.ProBass_17Fret or Instrument.ProBass_22Fret;
            if (isBass)
            {
                StarMultiplierThresholds = BassStarMultiplierThresholds;
            }

            if (!Player.IsReplay)
            {
                // Pro guitar shares the standard guitar engine parameters
                EngineParams = Player.EnginePreset.FiveFretGuitar.Create(StarMultiplierThresholds,
                    SoloBonusStarMultiplierThresholds, isBass);
            }
            else
            {
                EngineParams = (GuitarEngineParameters) Player.EngineParameterOverride;
            }

            if (EngineContainer != null)
            {
                GameManager.EngineManager.Unregister(EngineContainer);
                EngineContainer = null;
            }

            // Always auto-play; there is no input detection for pro guitar
            var engine = new YargProGuitarEngine(NoteTrack, SyncTrack, EngineParams, true);
            EngineContainer = GameManager.EngineManager.Register(engine, NoteTrack, Chart, Player.RockMeterPreset);

            HitWindow = EngineParams.HitWindow;

            YargLogger.LogFormatDebug("Note count: {0}", NoteTrack.Notes.Count);

            engine.OnNoteHit += OnNoteHit;
            engine.OnNoteMissed += OnNoteMissed;

            engine.OnSustainStart += OnSustainStart;
            engine.OnSustainEnd += OnSustainEnd;

            engine.OnSoloStart += OnSoloStart;
            engine.OnSoloEnd += OnSoloEnd;

            engine.OnStarPowerPhraseHit += OnStarPowerPhraseHit;
            engine.OnStarPowerPhraseMissed += OnStarPowerPhraseMissed;
            engine.OnStarPowerStatus += OnStarPowerStatus;
            engine.OnStarPowerReady += OnStarPowerReady;

            engine.OnCountdownChange += OnCountdownChange;

            EngineContainer.OnHappinessOverFail += OnHappinessOverFail;
            EngineContainer.OnHappinessNearFail += OnHappinessNearFail;

            return engine;
        }

        protected override void FinishInitialization()
        {
            base.FinishInitialization();

            ApplyHighwayWidthScale();
            ApplyStrikelineOffset();
            HideScoringVisuals();

            _layout.Initialize(this);
            RefreshLayoutChart();
            _layout.ResetLayout(0);

            LaneCount = _layout.LaneCount;
            LaneElement.DefineLaneScale(Player.Profile.CurrentInstrument, LaneCount);
        }

        private void ApplyStrikelineOffset()
        {
            float offset = _layout.StrikelineOffset;
            if (Mathf.Approximately(offset, 0f))
            {
                return;
            }

            // Slide the track, everything spawned on it, the strikeline furniture and the side
            // stripes together so the hit point moves but the camera stays where the preset put it.
            ShiftAlongTrack(TrackMaterial != null ? TrackMaterial.transform.parent : null, offset);
            ShiftAlongTrack(NotePool != null ? NotePool.transform.parent : null, offset);
            ShiftAlongTrack(_layout.transform.parent, offset);
            ShiftAlongTrack(IndicatorStripes != null ? IndicatorStripes.transform.parent : null, offset);
        }

        private static void ShiftAlongTrack(Transform target, float offset)
        {
            if (target == null)
            {
                return;
            }

            var position = target.localPosition;
            position.z += offset;
            target.localPosition = position;
        }

        private void HideScoringVisuals()
        {
            // Star power and combo feedback are meaningless while the track auto-plays, and the
            // bars sit right where the fret numbers go. Keep the components alive (the base
            // player still drives them) but stop them from rendering.
            HideVisual(StarpowerBar);
            HideVisual(ComboMeter);
            HideVisual(SunburstEffects);
        }

        private static void HideVisual(Component component)
        {
            if (component == null)
            {
                return;
            }

            foreach (var renderer in component.GetComponentsInChildren<Renderer>(true))
            {
                renderer.enabled = false;
            }

            foreach (var particles in component.GetComponentsInChildren<ParticleSystem>(true))
            {
                particles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            }
        }

        private void ApplyHighwayWidthScale()
        {
            float scale = _layout.HighwayWidthScale;
            if (Mathf.Approximately(scale, 1f))
            {
                return;
            }

            // Stretch the whole highway sideways so more of the neck fits at once.
            // Text already in the prefab (combo meter and friends) is un-stretched again;
            // text spawned later by the layout and note elements handles this itself.
            var cachedTransform = transform;
            cachedTransform.localScale = new Vector3(scale, 1f, 1f);

            foreach (var text in GetComponentsInChildren<TMP_Text>(true))
            {
                var textTransform = text.transform;

                // Text on objects that were turned to run along the highway (the side bars) is not stretched
                if (Mathf.Abs(Vector3.Dot(textTransform.right, cachedTransform.right)) < 0.7f)
                {
                    continue;
                }

                textTransform.localScale = textTransform.localScale.WithX(textTransform.localScale.x / scale);
            }
        }

        private void RefreshLayoutChart()
        {
            _layout.SetChart(NoteTrack);
            _shiftIndicators = _layout.GetShiftIndicators(Beatlines);
            _shiftIndicatorIndex = 0;
        }

        private void ResetShiftIndicators(double time)
        {
            _shiftIndicatorIndex = 0;
            while (_shiftIndicatorIndex < _shiftIndicators.Count && _shiftIndicators[_shiftIndicatorIndex].Time < time)
            {
                _shiftIndicatorIndex++;
            }
        }

        private void UpdateShiftIndicators(double visualTime)
        {
            if (_shiftIndicatorPool == null)
            {
                return;
            }

            while (_shiftIndicatorIndex < _shiftIndicators.Count
                && _shiftIndicators[_shiftIndicatorIndex].Time <= visualTime + SpawnTimeOffset)
            {
                // Skip this frame if the pool is full
                if (!_shiftIndicatorPool.CanSpawnAmount(1))
                {
                    break;
                }

                var poolable = _shiftIndicatorPool.TakeWithoutEnabling();
                if (poolable == null)
                {
                    YargLogger.LogWarning("Attempted to spawn shift indicator, but it's at its cap!");
                    break;
                }

                ((ProGuitarShiftIndicatorElement) poolable).Indicator = _shiftIndicators[_shiftIndicatorIndex];
                poolable.EnableFromPool();

                _shiftIndicatorIndex++;
            }
        }

        protected override void ResetDifficulty(double time)
        {
            Engine.ReplaceChart(NoteTrack);
            base.ResetDifficulty(time);

            RefreshLayoutChart();
            _layout.ResetLayout(time);
            ResetShiftIndicators(time);
        }

        public override void SetPracticeSection(uint start, uint end)
        {
            base.SetPracticeSection(start, end);

            RefreshLayoutChart();
            _layout.ResetLayout(0);
        }

        public override void ResetPracticeSection()
        {
            base.ResetPracticeSection();

            _layout.ResetLayout(0);
            ResetShiftIndicators(0);
        }

        public override void SetReplayTime(double time)
        {
            base.SetReplayTime(time);

            _layout.ResetLayout(time);
            ResetShiftIndicators(time);
        }

        protected override void UpdateVisuals(double visualTime)
        {
            base.UpdateVisuals(visualTime);

            _layout.UpdateLayout(visualTime);
            UpdateShiftIndicators(visualTime);

            // Lanes are positioned before the window offset is applied, so keep them in sync
            float offset = _layout.CurrentXOffset;
            foreach (var lane in LanePool.AllSpawned)
            {
                (lane as LaneElement)?.OffsetXPosition(offset);
            }
        }

        protected override void ResetVisuals()
        {
            base.ResetVisuals();

            _layout.ResetLayout(0);
            ResetShiftIndicators(0);

            if (_shiftIndicatorPool != null)
            {
                _shiftIndicatorPool.ReturnAllObjects();
            }
        }

        public override void SetStemMuteState(bool muted)
        {
            if (IsStemMuted != muted)
            {
                GameManager.ChangeStemMuteState(_stem, muted);
                IsStemMuted = muted;
            }
        }

        public override void SetStarPowerFX(bool active)
        {
            GameManager.ChangeStemReverbState(_stem, active);
        }

        protected override void InitializeSpawnedNote(IPoolable poolable, ProGuitarNote note)
        {
            ((ProGuitarNoteElement) poolable).NoteRef = note;
        }

        protected override void InitializeSpawnedLane(LaneElement lane, ProGuitarNote note)
        {
            lane.SetAppearance(Player.Profile.CurrentInstrument, note.Fret, _layout.GetNoteBaseX(note),
                _layout.GetStringColor(note.String));
            lane.OffsetXPosition(_layout.CurrentXOffset);
        }

        protected override void InitializeBRELane(LaneElement lane, int laneIndex)
        {
            // Big rock endings are not scored for pro guitar
        }

        protected override void RescaleLanesForBRE()
        {
        }

        protected override void StartBRE(double timeStart, double timeEnd)
        {
            // Big rock endings are auto-played as regular notes, so no BRE lanes are shown
        }

        protected override void OnNoteHit(int index, ProGuitarNote chordParent)
        {
            base.OnNoteHit(index, chordParent);

            if (GameManager.Paused) return;

            foreach (var note in chordParent.AllNotes)
            {
                (NotePool.GetByKey(note) as ProGuitarNoteElement)?.HitNote();
            }

            _layout.OnNoteHit(chordParent);
        }

        protected override void OnNoteMissed(int index, ProGuitarNote chordParent)
        {
            base.OnNoteMissed(index, chordParent);

            foreach (var note in chordParent.AllNotes)
            {
                (NotePool.GetByKey(note) as ProGuitarNoteElement)?.MissNote();
            }

            _layout.OnNoteMissed(chordParent);
        }

        private void OnSustainStart(ProGuitarNote parent)
        {
            _layout.OnSustainStateChanged(parent, true);
        }

        private void OnSustainEnd(ProGuitarNote parent, double timeEnded, bool finished)
        {
            foreach (var note in parent.AllNotes)
            {
                if (parent.IsDisjoint && parent != note)
                {
                    continue;
                }

                (NotePool.GetByKey(note) as ProGuitarNoteElement)?.SustainEnd(finished);
            }

            _layout.OnSustainStateChanged(parent, false);
        }

        protected override bool InterceptInput(ref GameInput input)
        {
            // Ignore SP in practice mode
            if (input.GetAction<ProGuitarAction>() == ProGuitarAction.StarPower && GameManager.IsPractice) return true;

            return false;
        }

        public override (ReplayFrame Frame, ReplayStats Stats) ConstructReplayData()
        {
            var frame = new ReplayFrame(Player.Profile, EngineParams, Engine.EngineStats, ReplayInputs.ToArray());
            return (frame, Engine.EngineStats.ConstructReplayStats(Player.Profile.Name, Player.IsReplay));
        }
    }
}
