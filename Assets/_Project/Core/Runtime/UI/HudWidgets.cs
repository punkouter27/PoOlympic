using UnityEngine;
using UnityEngine.UIElements;

namespace PoOlympic
{
    /// <summary>Athlete status at a glance, two bars and no text (standings rows): top = balance (full and green = the
    /// centre of mass well inside the feet, short and red = going over), bottom = effort (how hard the joints work),
    /// shading from cyan to red as the athlete tires.</summary>
    public class StatusBars : VisualElement
    {
        float _balance = 1f, _effort, _fatigue;
        static readonly Color Track = new(1f, 1f, 1f, 0.14f), Fresh = new(0.47f, 0.86f, 1f), Spent = new(1f, 0.35f, 0.35f);
        static readonly Color High = new(0.35f, 0.9f, 0.55f), Mid = new(1f, 0.8f, 0.25f), Low = new(1f, 0.35f, 0.35f);

        /// <summary>0..1 → green (high), amber (middle), red (low): the balance bar, and the story strip's "tired %".</summary>
        public static Color ColorOf(float v) => v >= 0.7f ? High : v >= 0.4f ? Color.Lerp(Mid, High, (v - 0.4f) / 0.3f) : Color.Lerp(Low, Mid, v / 0.4f);

        public StatusBars()
        {
            AddToClassList("bh-status");
            generateVisualContent += Draw;
        }

        public void Set(float balance, float effort, float fatigue)
        {
            balance = Mathf.Clamp01(balance); effort = Mathf.Clamp01(effort); fatigue = Mathf.Clamp01(fatigue);
            if (Mathf.Abs(balance - _balance) < 0.02f && Mathf.Abs(effort - _effort) < 0.02f && Mathf.Abs(fatigue - _fatigue) < 0.02f) return;
            _balance = balance; _effort = effort; _fatigue = fatigue;
            MarkDirtyRepaint();
        }

        void Draw(MeshGenerationContext ctx)
        {
            var r = contentRect;
            if (r.width < 8 || r.height < 8) return;
            float h = r.height * 0.3f;
            Bar(ctx.painter2D, r.xMin, r.yMin + r.height * 0.12f, r.width, h, _balance, ColorOf(_balance));
            Bar(ctx.painter2D, r.xMin, r.yMax - r.height * 0.12f - h, r.width, h, _effort, Color.Lerp(Fresh, Spent, _fatigue));
        }

        static void Bar(Painter2D p, float x, float y, float w, float h, float value, Color fill)
        {
            p.fillColor = Track;
            p.BeginPath(); p.MoveTo(new Vector2(x, y)); p.LineTo(new Vector2(x + w, y)); p.LineTo(new Vector2(x + w, y + h)); p.LineTo(new Vector2(x, y + h)); p.ClosePath(); p.Fill();
            if (value <= 0.01f) return;
            p.fillColor = fill;
            float v = w * value;
            p.BeginPath(); p.MoveTo(new Vector2(x, y)); p.LineTo(new Vector2(x + v, y)); p.LineTo(new Vector2(x + v, y + h)); p.LineTo(new Vector2(x, y + h)); p.ClosePath(); p.Fill();
        }
    }
}
