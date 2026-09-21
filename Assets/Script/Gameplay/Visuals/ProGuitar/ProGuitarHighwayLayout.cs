using System.Collections.Generic;
using UnityEngine;
using YARG.Core.Chart;
using YARG.Gameplay.Player;

namespace YARG.Gameplay.Visuals
{
    /// <summary>
    /// A hint that the visible range is about to move a long way, shown on the side the notes will come from.
    /// </summary>
    public struct ProGuitarShiftIndicator
    {
        public double Time;
        public bool   LeftSide;
    }

    /// <summary>
    /// Decides where Pro Guitar notes live on the highway and draws the strikeline furniture
    /// (strings, frets, labels) that goes with that arrangement.
    /// </summary>
    /// <remarks>
    /// The player and note element only talk to this abstraction, so alternative arrangements
    /// (for example a Rock Band 3 style "one lane per string" highway) can be added by writing
    /// another subclass and dropping it into a separate visual prefab.
    /// </remarks>
    public abstract class ProGuitarHighwayLayout : MonoBehaviour
    {
        protected ProGuitarPlayer Player { get; private set; }

        /// <summary>
        /// Number of lanes the layout divides the track width into. Used to size lane effects.
        /// </summary>
        public abstract int LaneCount { get; }

        /// <summary>
        /// How much wider than a standard highway this layout wants to be. The player scales the
        /// whole highway horizontally by this amount; layout coordinates stay in standard units.
        /// </summary>
        public virtual float HighwayWidthScale => 1f;

        /// <summary>
        /// Tilt (degrees, leaning back from vertical) applied to standing text so it faces the camera.
        /// </summary>
        public virtual float TextTilt => 25f;

        /// <summary>
        /// How far along the track (negative = toward the camera) the strikeline, notes and highway are
        /// moved from their standard position. Lets the layout use the space normally taken by the
        /// star power bar and combo meter.
        /// </summary>
        public virtual float StrikelineOffset => 0f;

        /// <summary>
        /// Horizontal offset currently applied by the layout (for example while the fret window slides).
        /// Positions returned by <see cref="GetNoteX"/> already include this.
        /// </summary>
        public virtual float CurrentXOffset => 0f;

        public virtual void Initialize(ProGuitarPlayer player)
        {
            Player = player;
        }

        /// <summary>
        /// Called whenever the set of notes changes (initial load, difficulty change, practice section).
        /// </summary>
        public abstract void SetChart(InstrumentDifficulty<ProGuitarNote> chart);

        /// <summary>
        /// Indicators to show ahead of large range changes. Called after <see cref="SetChart"/>.
        /// </summary>
        public virtual List<ProGuitarShiftIndicator> GetShiftIndicators(IReadOnlyList<Beatline> beatlines)
        {
            return new List<ProGuitarShiftIndicator>();
        }

        /// <summary>
        /// Jumps the layout to the state it should be in at the given song time, with no animation.
        /// </summary>
        public abstract void ResetLayout(double time);

        public abstract void UpdateLayout(double visualTime);

        /// <summary>
        /// The horizontal position of a note, relative to the track center, including any current offset.
        /// </summary>
        public abstract float GetNoteX(ProGuitarNote note);

        /// <summary>
        /// The horizontal position of a note before any offset is applied. Used for lanes, which are offset separately.
        /// </summary>
        public abstract float GetNoteBaseX(ProGuitarNote note);

        /// <summary>
        /// The height of a note above the highway.
        /// </summary>
        public abstract float GetNoteY(ProGuitarNote note);

        /// <summary>
        /// The width of a note's body.
        /// </summary>
        public abstract float GetNoteWidth(ProGuitarNote note);

        public abstract Color GetStringColor(int stringIndex);

        public virtual void OnNoteHit(ProGuitarNote note)
        {
        }

        public virtual void OnNoteMissed(ProGuitarNote note)
        {
        }

        public virtual void OnSustainStateChanged(ProGuitarNote note, bool held)
        {
        }
    }
}
