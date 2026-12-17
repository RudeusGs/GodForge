shader_type canvas_item;

uniform vec4 glow_color : source_color = vec4(1.0, 0.45, 0.15, 1.0);
uniform float intensity : hint_range(0.0, 4.0) = 1.4;

void fragment() {
	vec4 tex = texture(TEXTURE, UV);
	COLOR = vec4(tex.rgb * glow_color.rgb * intensity, tex.a);
}
