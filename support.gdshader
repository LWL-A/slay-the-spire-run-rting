shader_type canvas_item;

// 只需要传入一张守护贴图
uniform sampler2D tex_protect : source_color, repeat_enable;

// 为两段分别定义染色（默认为白色即原色，你可以把第二段调成青色或金色）
uniform vec4 self_tint : source_color = vec4(1.0, 1.0, 1.0, 1.0);
uniform vec4 other_tint : source_color = vec4(0.8, 1.2, 1.4, 1.0); 

uniform float fill_amount : hint_range(0.0, 1.0) = 1.0;
uniform vec2 ratios = vec2(0.5, 0.5); // x=自己, y=队友
uniform float tiling = 1.0;

void fragment() {
    vec2 uv = UV;

    if (fill_amount <= 0.0 || uv.x > fill_amount) {
        discard;
    }

    float sum = ratios.x + ratios.y;
    if (sum <= 0.00001) { discard; }
    vec2 n = ratios / sum; 

    float local_u = uv.x / max(fill_amount, 0.00001);
    vec2 tiled_uv = vec2(fract(uv.x * tiling), uv.y);
    
    // 采样同一张贴图
    vec4 base_color = texture(tex_protect, tiled_uv);

    // 根据区域乘以不同的颜色
    if (local_u < n.x) {
        // 守护自己区域：应用 self_tint
        COLOR = base_color * self_tint;
    } else {
        // 守护队友区域：应用 other_tint
        COLOR = base_color * other_tint;
    }
}