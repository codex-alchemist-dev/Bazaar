#version 450
// An overlay triangle is a flat, alpha-blended colour; the blend state does the transparency. Antialiasing is left to the
// geometry (lines and rings are drawn with a pixel-width quad, no coverage ramp).
layout(location = 0) in vec4 inColour;
layout(location = 0) out vec4 outColour;

void main() {
    outColour = inColour;
}
