using Astra.Sdk;
using UnityEngine;

namespace AstraCinderia
{
    // A brief cyan tracer projected from the two world points. No custom shaders or game assets.
    internal sealed class Spark
    {
        Camera camera;
        Vector3 from, to;
        float started;
        bool gold;
        public bool Active => camera && Time.time - started < 0.23f && AstraSdk.Drawn;
        public void Clear() => camera = null;

        public void Start(Camera cam, Vector3 source, Vector3 target, bool resource = false)
        {
            gold = resource;
            camera = cam;
            from = source;
            to = target;
            started = Time.time;
        }

        public void Paint()
        {
            if (!Active || Event.current.type != EventType.Repaint) return;
            var a = camera.WorldToScreenPoint(from);
            var b = camera.WorldToScreenPoint(to);
            if (a.z <= 0 || b.z <= 0) return;
            var pivot = new Vector2(a.x, Screen.height - a.y);
            var d = new Vector2(b.x - a.x, a.y - b.y);
            float t = Mathf.Clamp01((Time.time - started) / 0.23f);
            var original = GUI.matrix;
            var tint = GUI.color;
            try
            {
                GUIUtility.RotateAroundPivot(Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg, pivot);
                float end = Mathf.Min(1, t * 4) * d.magnitude;
                float start = t * t * d.magnitude;
                float width = Mathf.Max(1.2f, Screen.height / 600f);
                var light = gold ? new Color(1f, 0.78f, 0.28f, 1 - t) : new Color(0.34f, 0.95f, 1, 1 - t);
                Stroke(pivot, start, end, 4 * width, light * new Color(1, 1, 1, 0.28f));
                Stroke(pivot, start, end, width, Color.Lerp(light, Color.white, 0.35f * (1 - t)));
                Stroke(pivot, end - 2 * width, end + 2 * width, 4 * width, light);
            }
            finally { GUI.matrix = original; GUI.color = tint; }
        }

        static void Stroke(Vector2 pivot, float start, float end, float width, Color color)
        {
            GUI.color = color;
            GUI.DrawTexture(new Rect(pivot.x + start, pivot.y - width / 2, end - start, width),
                Texture2D.whiteTexture);
        }
    }
}
