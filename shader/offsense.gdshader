shader_type canvas_item;

// 三张纹理：红、紫、金
uniform sampler2D tex_damage  : source_color, repeat_enable;
uniform sampler2D tex_poison  : source_color, repeat_enable;
uniform sampler2D tex_support : source_color, repeat_enable;

// 总填充比例 [0, 1]
uniform float fill_amount : hint_range(0.0, 1.0) = 1.0;

// 比例：x=红, y=紫, z=金（不要求和为1，内部会归一化）
uniform vec3 ratios = vec3(1.0, 0.0, 0.0);

// 整条条纹的水平平铺倍数（可按需要调节）
uniform float tiling = 1.0;

void fragment() {
    vec2 uv = UV;

    // 默认透明
    COLOR = vec4(0.0);

    // 归一化 ratios（先算，后面要用到）
    float sum = ratios.x + ratios.y + ratios.z;

    // 只有在：有填充、在填充范围内、并且 ratios 有效时才绘制
    if (fill_amount > 0.0 && uv.x <= fill_amount && sum > 0.00001) {
        vec3 n = ratios / sum; // n.x + n.y + n.z == 1

        // 将当前像素在进度条内的位置映射到 [0,1]
        float local_u = uv.x / max(fill_amount, 0.00001);

        float r_end = n.x;
        float p_end = n.x + n.y; // 到这里为止是红+紫

        // 采样用的 UV：使用原始 uv.x 做平铺，避免随比例变化而拉伸
        vec2 tiled_uv = vec2(fract(uv.x * tiling), uv.y);

        vec4 col;

        if (local_u < r_end) {
            // 红条区域
            col = texture(tex_damage, tiled_uv);
        } else if (local_u < p_end) {
            // 紫条区域
            col = texture(tex_poison, tiled_uv);
        } else {
            // 金条区域
            col = texture(tex_support, tiled_uv);
        }

        COLOR = col;
    }
}