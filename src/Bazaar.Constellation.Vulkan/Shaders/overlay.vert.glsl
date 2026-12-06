#version 450
// One vertex of an overlay triangle (lines, dashes, ring segments, arrowheads, tints). Per-vertex: x, y, space, padding,
// then colour r, g, b, a (OverlayCanvas layout, 32 bytes). Space 0 is world space, mapped by the view push block like the
// nodes; space 1 is clip space already, which is how a full-surface tint covers everything.
layout(location = 0) in vec3 inPosition;
layout(location = 1) in vec4 inColour;

layout(location = 0) out vec4 outColour;

layout(push_constant) uniform View {
    vec2 offset;
    vec2 scale;
} view;

void main() {
    vec2 clip = inPosition.z > 0.5 ? inPosition.xy : (inPosition.xy - view.offset) * view.scale;
    gl_Position = vec4(clip, 0.0, 1.0);
    outColour = inColour;
}
