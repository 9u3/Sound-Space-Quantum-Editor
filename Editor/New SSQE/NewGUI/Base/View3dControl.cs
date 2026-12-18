using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;

namespace New_SSQE.NewGUI.Base
{
    // Renders a 3D scene into a multisampled framebuffer with a transparent background,
    // then composites it over whatever was drawn beneath this control's rect
    internal abstract class View3dControl : Control
    {
        private int fbo;
        private int msaa_fbo;
        private int rbo;
        private int fbo_tex;
        private readonly int depthRbo;

        private readonly int ViewVAO;
        private readonly int ViewVBO;

        private bool renderBegan = false;
        private bool renderEnded = false;

        public View3dControl(float x, float y, float w, float h) : base(x, y, w, h)
        {
            GLState.CreateFBO(out fbo, out msaa_fbo, out rbo, out fbo_tex);

            depthRbo = GL.GenRenderbuffer();

            (ViewVAO, ViewVBO) = GLState.NewVAO_VBO(2, 2);
            GLState.BufferData(ViewVBO, GLVerts.TextureWithoutAlpha(-1, -1, 2, 2));
        }

        public override void Update()
        {
            base.Update();

            Box2i screenRect = MainWindow.Instance.ClientRectangle;
            float x = 2 * (rect.X / screenRect.Width) - 1;
            float y = 1 - 2 * ((rect.Y + rect.Height) / screenRect.Height);
            float w = 2 * (rect.Width / screenRect.Width);
            float h = 2 * (rect.Height / screenRect.Height);

            GLState.BufferData(ViewVBO, GLVerts.TextureWithoutAlpha(x, y, w, h));
            GLState.AllocateFBO(rect.Width, rect.Height, msaa_fbo, rbo, fbo_tex);

            GLState.EnableRBO(depthRbo);
            GL.RenderbufferStorageMultisample(RenderbufferTarget.Renderbuffer, Math.Min(MainWindow.MaxSamples, 32),
                InternalFormat.DepthComponent24, (int)rect.Width, (int)rect.Height);
            GLState.EnableFBO(msaa_fbo);
            GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, RenderbufferTarget.Renderbuffer, depthRbo);
            GLState.DisableFBO_RBO();
        }

        public void BeginFBORender()
        {
            renderBegan = true;

            GL.ClearColor(0f, 0f, 0f, 0f);
            GLState.BeginFBORender(0, 0, rect.Width, rect.Height, msaa_fbo);
            GL.Clear(ClearBufferMask.DepthBufferBit);
            GL.ClearColor(0f, 0f, 0f, 1f);

            // Store premultiplied color so the scene composites cleanly over the controls beneath it
            GL.BlendFuncSeparate(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha, BlendingFactor.One, BlendingFactor.OneMinusSrcAlpha);
        }

        public void EndFBORender()
        {
            renderEnded = true;

            GLState.EndFBORender(0, 0, rect.Width, rect.Height, fbo, msaa_fbo);

            Box2i screenRect = MainWindow.Instance.ClientRectangle;
            GL.Viewport(0, 0, screenRect.Width, screenRect.Height);

            GL.BlendFunc(BlendingFactor.One, BlendingFactor.OneMinusSrcAlpha);
            GLState.EnableTextureUnit(Shader.FBOTexture, TextureUnit.Texture3);
            GLState.EnableTexture(fbo_tex);
            GLState.DrawTriangles(ViewVAO, 0, 6);
            GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
        }

        public override void PostRender(float mousex, float mousey, float frametime)
        {
            base.PostRender(mousex, mousey, frametime);

            if (renderBegan && !renderEnded)
                throw new InvalidOperationException("Framebuffer render must be stopped if started!");
            if (!renderBegan && renderEnded)
                throw new InvalidOperationException("Framebuffer render must be started if stopped!");

            renderBegan = false;
            renderEnded = false;
        }
    }
}
