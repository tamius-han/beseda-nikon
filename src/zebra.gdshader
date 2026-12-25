shader_type canvas_item;
uniform float high = 2.0;
uniform float low = -1.0;
uniform bool clipping = false;

void fragment() {
    float luma = dot(COLOR.rgb, vec3(0.299, 0.587, 0.114));
    float peak = max(COLOR.r, max(COLOR.g, COLOR.b));
    bool stripe = mod(FRAGCOORD.x + FRAGCOORD.y, 12.0) < 6.0;
    if (stripe && luma >= high - 0.001) COLOR.rgb = vec3(0.0);
    if (stripe && luma <= low + 0.001) COLOR.rgb = vec3(0.314, 0.114, 0.557); // #501d8e
    // solid colour: red where any channel is blown, blue where all are black
    if (clipping && peak >= 0.995) COLOR.rgb = vec3(1.0, 0.0, 0.0);
    if (clipping && peak <= 0.008) COLOR.rgb = vec3(0.0, 0.0, 1.0);
}
