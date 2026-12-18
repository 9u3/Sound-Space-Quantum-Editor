using New_SSQE.NewMaps;
using New_SSQE.Misc.Static;
using New_SSQE.Objects;
using New_SSQE.Preferences;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using System.Drawing;
using New_SSQE.NewGUI.Base;
using New_SSQE.Objects.Other;

namespace New_SSQE.NewGUI.Controls
{
    // Perspective preview of approaching notes, drawn over the editable 2D grid.
    // The camera is framed so the hit plane (z = 0) lines up exactly with the 2D grid's cells.
    internal class GuiGrid3d : View3dControl
    {
        private const float BaseFov = 70f;
        private const float SpawnDepth = 12f;
        private const float HitFadeMs = 120f;

        private const float NoteHalfSize = 0.375f; // matches the 2D grid's note size (0.75 of a cell)
        private const float FrameThickness = 0.08f;
        private const float FrameDepth = 0.1f;
        private const float CornerRadius = 0.12f;
        private const int CornerSegments = 6;

        private readonly int noteVAO;
        private readonly int noteVBO;
        private readonly int noteInstanceVBO;
        private int noteVertexCount;
        private int noteInstanceCount;
        private float[] instanceData = new float[256];

        private readonly int guideVAO;
        private readonly int guideVBO;
        private readonly int guideInstanceVBO;
        private int guideVertexCount;

        public static bool OverlayActive => Settings.preview3d.Value && Mapping.Current.RenderMode != ObjectRenderMode.Special;

        public GuiGrid3d(float x, float y, float w, float h) : base(x, y, w, h)
        {
            (noteVAO, noteVBO) = GLState.NewVAO_VBO(3, 3);
            noteInstanceVBO = AddInstanceBuffer(noteVAO);

            (guideVAO, guideVBO) = GLState.NewVAO_VBO(3, 3);
            guideInstanceVBO = AddInstanceBuffer(guideVAO);

            float[] guideInstance = [0, 0, 0, 0, 1, 1, 0, 0];
            GLState.EnableVBO(guideInstanceVBO);
            GL.BufferData(BufferTarget.ArrayBuffer, guideInstance.Length * sizeof(float), guideInstance, BufferUsage.StaticDraw);
            GLState.EnableVBO(0);
        }

        // Per-instance attributes: location 2 = (x, y, z, colorIndex), location 3 = (alpha, scale, highlight, unused)
        private static int AddInstanceBuffer(int vao)
        {
            GLState.EnableVAO(vao);

            int vbo = GL.GenBuffer();
            GLState.EnableVBO(vbo);

            GL.VertexAttribPointer(2, 4, VertexAttribPointerType.Float, false, 8 * sizeof(float), 0);
            GL.EnableVertexAttribArray(2);
            GL.VertexAttribDivisor(2, 1);
            GL.VertexAttribPointer(3, 4, VertexAttribPointerType.Float, false, 8 * sizeof(float), 4 * sizeof(float));
            GL.EnableVertexAttribArray(3);
            GL.VertexAttribDivisor(3, 1);

            GLState.DisableVAO_VBO();
            return vbo;
        }

        // Rounded square contour, counter-clockwise when viewed from +Z, with the outward normal at each point
        private static List<(Vector2 pos, Vector2 normal)> RoundedContour(float halfSize, float radius)
        {
            List<(Vector2, Vector2)> points = [];
            Vector2[] centers =
            [
                (halfSize - radius, -(halfSize - radius)),
                (halfSize - radius, halfSize - radius),
                (-(halfSize - radius), halfSize - radius),
                (-(halfSize - radius), -(halfSize - radius))
            ];

            for (int corner = 0; corner < 4; corner++)
            {
                float start = -MathHelper.PiOver2 + corner * MathHelper.PiOver2;

                for (int s = 0; s <= CornerSegments; s++)
                {
                    float angle = start + s * MathHelper.PiOver2 / CornerSegments;
                    Vector2 normal = (MathF.Cos(angle), MathF.Sin(angle));
                    points.Add((centers[corner] + normal * radius, normal));
                }
            }

            return points;
        }

        private static void AddTriangle(List<float> verts, Vector3 a, Vector3 b, Vector3 c, Vector3 na, Vector3 nb, Vector3 nc)
        {
            // Keep the winding counter-clockwise relative to the intended normal so back faces can be culled
            if (Vector3.Dot(Vector3.Cross(b - a, c - a), na + nb + nc) < 0)
            {
                (b, c) = (c, b);
                (nb, nc) = (nc, nb);
            }

            verts.AddRange([a.X, a.Y, a.Z, na.X, na.Y, na.Z]);
            verts.AddRange([b.X, b.Y, b.Z, nb.X, nb.Y, nb.Z]);
            verts.AddRange([c.X, c.Y, c.Z, nc.X, nc.Y, nc.Z]);
        }

        private static void AddQuad(List<float> verts, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 na, Vector3 nb, Vector3 nc, Vector3 nd)
        {
            AddTriangle(verts, a, b, c, na, nb, nc);
            AddTriangle(verts, a, c, d, na, nc, nd);
        }

        // Hollow rounded frame with beveled walls, in the style of the in-game note
        private static float[] BuildNoteMesh()
        {
            List<(Vector2 pos, Vector2 normal)> outer = RoundedContour(NoteHalfSize, CornerRadius);
            List<(Vector2 pos, Vector2 normal)> inner = RoundedContour(NoteHalfSize - FrameThickness, Math.Max(CornerRadius - FrameThickness, 0.02f));

            float front = FrameDepth / 2;
            float back = -FrameDepth / 2;
            Vector3 frontN = Vector3.UnitZ;
            Vector3 backN = -Vector3.UnitZ;

            List<float> verts = [];

            for (int i = 0; i < outer.Count; i++)
            {
                int j = (i + 1) % outer.Count;

                Vector2 o0 = outer[i].pos, o1 = outer[j].pos;
                Vector2 i0 = inner[i].pos, i1 = inner[j].pos;
                Vector3 on0 = new(outer[i].normal), on1 = new(outer[j].normal);
                Vector3 in0 = new(-inner[i].normal), in1 = new(-inner[j].normal);

                AddQuad(verts, (o0.X, o0.Y, front), (o1.X, o1.Y, front), (i1.X, i1.Y, front), (i0.X, i0.Y, front), frontN, frontN, frontN, frontN);
                AddQuad(verts, (o0.X, o0.Y, back), (i0.X, i0.Y, back), (i1.X, i1.Y, back), (o1.X, o1.Y, back), backN, backN, backN, backN);
                AddQuad(verts, (o0.X, o0.Y, back), (o1.X, o1.Y, back), (o1.X, o1.Y, front), (o0.X, o0.Y, front), on0, on1, on1, on0);
                AddQuad(verts, (i0.X, i0.Y, front), (i1.X, i1.Y, front), (i1.X, i1.Y, back), (i0.X, i0.Y, back), in0, in1, in1, in0);
            }

            return [.. verts];
        }

        // Corner rails running from the hit plane back to the spawn plane, plus the spawn plane's outline
        private static float[] BuildGuideLines()
        {
            List<float> verts = [];
            Vector2[] corners = [(-1.5f, -1.5f), (1.5f, -1.5f), (1.5f, 1.5f), (-1.5f, 1.5f)];

            void Line(Vector3 a, Vector3 b)
            {
                verts.AddRange([a.X, a.Y, a.Z, 0, 0, 1]);
                verts.AddRange([b.X, b.Y, b.Z, 0, 0, 1]);
            }

            for (int i = 0; i < 4; i++)
            {
                Vector2 a = corners[i];
                Vector2 b = corners[(i + 1) % 4];

                Line((a.X, a.Y, 0), (a.X, a.Y, -SpawnDepth));
                Line((a.X, a.Y, -SpawnDepth), (b.X, b.Y, -SpawnDepth));
            }

            return [.. verts];
        }

        public override float[] Draw()
        {
            float[] noteVerts = BuildNoteMesh();
            GLState.BufferData(noteVBO, noteVerts);
            noteVertexCount = noteVerts.Length / 6;

            float[] guideVerts = BuildGuideLines();
            GLState.BufferData(guideVBO, guideVerts);
            guideVertexCount = guideVerts.Length / 6;

            return [];
        }

        private void UpdateInstanceData(float approachFactor)
        {
            int colorCount = Settings.noteColors.Value.Count;
            float currentTime = Settings.currentTime.Value.Value;

            float approachRate = (Settings.approachRate.Value.Value + 1f) / 10f * Math.Max(approachFactor, 0.01f);
            float windowMs = 1000f / approachRate;
            float noteScale = Settings.noteScale.Value;
            bool fade = Settings.approachFade.Value;

            ObjectList<Note> notes = Mapping.Current.Notes;
            (int low, int high) = notes.SearchRange(currentTime - HitFadeMs, currentTime + windowMs);
            int range = Math.Max(high - low, 0);

            if (instanceData.Length < range * 8)
                instanceData = new float[range * 16];

            int count = 0;

            // Furthest notes first so translucent frames blend back to front
            for (int i = high - 1; i >= low; i--)
            {
                Note note = notes[i];
                float diff = note.Ms - currentTime;

                float z, alpha, scale;

                if (diff >= 0)
                {
                    float t = Math.Clamp(diff / windowMs, 0, 1);
                    z = -t * SpawnDepth;
                    alpha = Math.Min(1, (1 - t) * 10) * (fade ? Math.Min(1, (1 - t) * 2) : 1);
                    scale = noteScale;
                }
                else
                {
                    // Passed notes pop slightly and fade out on the hit plane
                    float p = Math.Clamp(-diff / HitFadeMs, 0, 1);
                    z = 0;
                    alpha = (1 - p) * (1 - p);
                    scale = noteScale * (1 + 0.1f * p);
                }

                if (alpha <= 0.004f)
                    continue;

                int o = count * 8;
                instanceData[o] = 1 - note.X;
                instanceData[o + 1] = note.Y - 1;
                instanceData[o + 2] = z;
                instanceData[o + 3] = i % colorCount;
                instanceData[o + 4] = alpha;
                instanceData[o + 5] = scale;
                instanceData[o + 6] = note.Selected ? 1 : 0;
                instanceData[o + 7] = 0;

                count++;
            }

            GLState.EnableVBO(noteInstanceVBO);
            GL.BufferData(BufferTarget.ArrayBuffer, count * 8 * sizeof(float), instanceData, BufferUsage.StreamDraw);
            GLState.EnableVBO(0);
            noteInstanceCount = count;
        }

        private record struct VfxState(float Brightness, float Contrast, float Saturation, float Blur, float Fov,
            Color Tint, Vector3 Position, float Rotation, float ApproachFactor);

        private static VfxState EvaluateVfx(float currentTime)
        {
            VfxState state = new(0.5f, 0.5f, 0.5f, 0, 1, Color.White, Vector3.Zero, 0, 1);
            ObjectList<MapObject> objects = Mapping.Current.VfxObjects;

            for (int i = 0; i < objects.Count; i++)
            {
                MapObject obj = objects[i];
                float ms = currentTime;

                if (obj.Ms > currentTime)
                    continue;

                if (i + 1 < objects.Count)
                {
                    MapObject next = objects[i + 1];

                    if (next.ID == obj.ID)
                        ms = Math.Min(ms, next.Ms);
                }

                float progress = (ms - obj.Ms) / obj.Duration;

                switch (obj.ID)
                {
                    case 2 when obj is Brightness temp:
                        state.Brightness = (float)Easing.Process(state.Brightness, temp.Intensity, progress, temp.Style, temp.Direction);
                        break;

                    case 3 when obj is Contrast temp:
                        state.Contrast = (float)Easing.Process(state.Contrast, temp.Intensity, progress, temp.Style, temp.Direction);
                        break;

                    case 4 when obj is Saturation temp:
                        state.Saturation = (float)Easing.Process(state.Saturation, temp.Intensity, progress, temp.Style, temp.Direction);
                        break;

                    case 5 when obj is Blur temp:
                        state.Blur = (float)Easing.Process(state.Blur, temp.Intensity, progress, temp.Style, temp.Direction);
                        break;

                    case 6 when obj is FOV temp:
                        state.Fov = (float)Easing.Process(state.Fov, temp.Intensity, progress, temp.Style, temp.Direction);
                        break;

                    case 7 when obj is Tint temp:
                        int r = (int)Easing.Process(state.Tint.R, temp.Color.R, progress, temp.Style, temp.Direction);
                        int g = (int)Easing.Process(state.Tint.G, temp.Color.G, progress, temp.Style, temp.Direction);
                        int b = (int)Easing.Process(state.Tint.B, temp.Color.B, progress, temp.Style, temp.Direction);

                        state.Tint = Color.FromArgb(Math.Clamp(r, 0, 255), Math.Clamp(g, 0, 255), Math.Clamp(b, 0, 255));
                        break;

                    case 8 when obj is Position temp:
                        float x = (float)Easing.Process(state.Position.X, temp.Pos.X, progress, temp.Style, temp.Direction);
                        float y = (float)Easing.Process(state.Position.Y, temp.Pos.Y, progress, temp.Style, temp.Direction);
                        float z = (float)Easing.Process(state.Position.Z, temp.Pos.Z, progress, temp.Style, temp.Direction);

                        state.Position = (x, y, z);
                        break;

                    case 9 when obj is Rotation temp:
                        state.Rotation = (float)Easing.Process(state.Rotation, temp.Degrees, progress, temp.Style, temp.Direction);
                        break;

                    case 10 when obj is ARFactor temp:
                        state.ApproachFactor = (float)Easing.Process(state.ApproachFactor, temp.Factor, progress, temp.Style, temp.Direction);
                        break;
                }
            }

            return state;
        }

        public override void Render(float mousex, float mousey, float frametime)
        {
            base.Render(mousex, mousey, frametime);

            if (!OverlayActive)
                return;

            VfxState vfx = EvaluateVfx(Settings.currentTime.Value.Value);
            float fov = MathHelper.DegreesToRadians(BaseFov * vfx.Fov);

            if (fov <= 0 || fov >= MathHelper.Pi)
                return;

            UpdateInstanceData(vfx.ApproachFactor);

            // Distance at which the 3x3 hit plane exactly fills the view at the base FOV
            float cameraDistance = 1.5f / MathF.Tan(MathHelper.DegreesToRadians(BaseFov) / 2);

            Matrix4 model = Matrix4.CreateTranslation(vfx.Position * (-1, 1, 1));
            Matrix4 view = Matrix4.CreateTranslation(0, 0, -cameraDistance) * Matrix4.CreateRotationZ(MathHelper.DegreesToRadians(vfx.Rotation));
            Matrix4 projection = Matrix4.CreatePerspectiveFieldOfView(fov, rect.Width / Math.Max(rect.Height, 1f), 0.05f, 100f);

            Shader shader = Shader.FBOObject3D;
            shader.UniformMatrix4("MVP", model * view * projection);
            shader.Uniform1("Brightness", vfx.Brightness);
            shader.Uniform1("Contrast", vfx.Contrast);
            shader.Uniform1("Saturation", vfx.Saturation);
            shader.Uniform3("Tint", vfx.Tint.R / 255f, vfx.Tint.G / 255f, vfx.Tint.B / 255f);
            Shader.FBOTexture.Uniform1("blur", vfx.Blur);

            BeginFBORender();

            GL.Enable(EnableCap.DepthTest);
            GL.DepthFunc(DepthFunction.Less);
            shader.Enable();

            Color guide = Settings.color1.Value;
            shader.Uniform4("FlatColor", guide.R / 255f, guide.G / 255f, guide.B / 255f, 0.12f);
            GLState.EnableVAO(guideVAO);
            GL.DrawArraysInstanced(PrimitiveType.Lines, 0, guideVertexCount, 1);

            if (noteInstanceCount > 0)
            {
                shader.Uniform4("FlatColor", 0, 0, 0, 0);
                GL.Enable(EnableCap.CullFace);
                GLState.EnableVAO(noteVAO);
                GL.DrawArraysInstanced(PrimitiveType.Triangles, 0, noteVertexCount, noteInstanceCount);
                GL.Disable(EnableCap.CullFace);
            }

            GL.Disable(EnableCap.DepthTest);

            EndFBORender();
        }
    }
}
