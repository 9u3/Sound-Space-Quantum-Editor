using New_SSQE.NewGUI.Base;

namespace New_SSQE.NewGUI.Shaders
{
    internal class SpectrogramShader : Shader
    {
        private const string vertex = @"#version 330 core
layout (location = 0) in vec2 aPosition;
layout (location = 1) in vec2 aTexCoord;

out vec2 texCoord;

uniform mat4 Projection;

void main()
{
    gl_Position = Projection * vec4(aPosition, 0.0f, 1.0f);
    texCoord = aTexCoord;
}";

        // Inferno-style heat ramp (polynomial fit), fading to transparent at low intensity
        private const string fragment = @"#version 330 core
out vec4 FragColor;
in vec2 texCoord;

uniform sampler2D texture0;

vec3 inferno(float t)
{
    const vec3 c0 = vec3(0.000218f, 0.001651f, -0.019480f);
    const vec3 c1 = vec3(0.106513f, 0.563956f, 3.932712f);
    const vec3 c2 = vec3(11.602493f, -3.972854f, -15.942394f);
    const vec3 c3 = vec3(-41.703996f, 17.436398f, 44.354145f);
    const vec3 c4 = vec3(77.162935f, -33.402359f, -81.807309f);
    const vec3 c5 = vec3(-71.319428f, 32.626064f, 73.209519f);
    const vec3 c6 = vec3(25.131126f, -12.242669f, -23.070325f);
    return clamp(c0 + t * (c1 + t * (c2 + t * (c3 + t * (c4 + t * (c5 + t * c6))))), 0.0f, 1.0f);
}

void main()
{
    // Gamma pushes the noise floor down so onsets and melodic lines stand out
    float v = pow(texture(texture0, texCoord).r, 1.8f);
    FragColor = vec4(inferno(v), smoothstep(0.08f, 0.7f, v) * 0.8f);
}";

        public SpectrogramShader() : base(vertex, fragment) { }
    }
}
