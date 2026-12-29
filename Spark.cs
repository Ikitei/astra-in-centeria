using Astra.Sdk;
using UnityEngine;

namespace AstraCinderia
{
    // An ink-edged streak and a four-point flare in the camera plane.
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
                var light = gold ? new Color(1f, 0.78f, 0.28f, 1 - t) : new Color(0.38f, 0.91f, 0.86f, 1 - t);
                var ink = new Color(.028f, .036f, .065f, .86f * (1-t));
                Stroke(pivot, start-width, end+width, 3 * width, ink);
                Stroke(pivot, start, end, 2 * width, light);
                Stroke(pivot, start, end, width, Color.Lerp(light, Color.white, 0.35f * (1 - t)));
                // Offset the pivot along the already rotated ray. Draw tapered sparks.
                float size = width * (3 + 5 * Mathf.Sin(t * Mathf.PI));
                var tip = pivot + Vector2.right * end;
                for (int i = 0; i < 4; i++)
                {
                    float length = size * (i % 2 == 0 ? 1.25f : .72f);
                    Stroke(tip, 0, length + width, 3 * width, ink);
                    Stroke(tip, 0, length, 1.4f * width, light);
                    Stroke(tip, 0, length * .50f, 2 * width, new Color(1, .96f, .8f, 1-t));
                    // Compose in local coordinates so the centre remains at the tip.
                    GUI.matrix = GUI.matrix * Matrix4x4.TRS(new Vector3(tip.x,tip.y,0),
                        Quaternion.AngleAxis(90, Vector3.forward), Vector3.one)
                        * Matrix4x4.Translate(new Vector3(-tip.x,-tip.y,0));
                }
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
