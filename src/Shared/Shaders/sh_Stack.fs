// The same picture many times on one place, in one go, as a target with 8 bits per colour would end up. There every single
// layer is rounded: a faint light adds nothing however often it comes, and a faint picture stops before it covers.
// v_BlendRange.x: how many; .y: 0 raises the target to the end value (Max), 1 lowers it (Min), 2 adds light.
layout(location = 1) in lowp vec4 v_Colour;
layout(location = 2) in highp vec2 v_TexCoord;
layout(location = 4) in highp vec2 v_BlendRange;

layout(set = 0, binding = 0) uniform lowp texture2D m_Texture;
layout(set = 0, binding = 1) uniform lowp sampler m_Sampler;

layout(location = 0) out vec4 o_Colour;

void main(void)
{
    highp vec4 one = v_Colour * texture(sampler2D(m_Texture, m_Sampler), v_TexCoord);
    highp vec3 full = one.rgb * 255.0;
    highp float stop = one.a > 0.0 ? 0.5 / one.a : 1000.0; // a layer changes nothing once the target is this near
    if (v_BlendRange.y > 1.5)
        o_Colour = vec4(min(floor(full * one.a + 0.5) * v_BlendRange.x / 255.0, vec3(1.0)), 1.0);
    else if (v_BlendRange.y > 0.5)
        o_Colour = vec4(min(floor(full + stop) / 255.0, vec3(1.0)), 0.0);
    else
        o_Colour = vec4(max(ceil(full - stop) / 255.0, vec3(0.0)), 1.0 - pow(max(1.0 - one.a, 0.0), v_BlendRange.x));
}
