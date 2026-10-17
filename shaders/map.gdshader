// Province index map renderer.
//
// The map is a raster index texture: every pixel's RGB encodes one province id
// (r<<16 | g<<8 | b), exactly like the generated data/map/provinces.bmp.
// Colour is looked up per pixel from a 1D palette texture, so ownership can change
// without ever rebuilding geometry (spec §4.1).
//
// Borders are derived on the fly by comparing neighbouring id texels:
//   * province border  -> neighbour has a different province id
//   * nation border    -> neighbour belongs to a different nation
//   * coastline        -> sea (id 0) next to land
shader_type canvas_item;

uniform sampler2D id_tex : filter_nearest, repeat_disable;
uniform sampler2D color_lut : filter_nearest, repeat_disable;
uniform sampler2D nation_lut : filter_nearest, repeat_disable;
uniform float lut_width = 3634.0;
uniform vec2 map_size = vec2(5632.0, 2816.0);

uniform int hover_id = 0;
uniform int selected_id = 0;
uniform float province_border_darken = 0.16;
uniform float nation_border_darken = 0.52;
uniform float hover_boost = 0.22;
uniform float selected_boost = 0.34;

float decode_id(vec3 c) {
    return floor(c.r * 255.0 + 0.5) * 65536.0
         + floor(c.g * 255.0 + 0.5) * 256.0
         + floor(c.b * 255.0 + 0.5);
}

vec3 lut_color(float id) {
    return texture(color_lut, vec2((id + 0.5) / lut_width, 0.5)).rgb;
}

float lut_nation(float id) {
    return floor(texture(nation_lut, vec2((id + 0.5) / lut_width, 0.5)).r * 255.0 + 0.5);
}

void fragment() {
    vec3 map_color = texture(id_tex, UV).rgb;
    float id = decode_id(map_color);

    vec2 px = 1.0 / map_size;
    float id_l = decode_id(texture(id_tex, UV + vec2(-px.x, 0.0)).rgb);
    float id_r = decode_id(texture(id_tex, UV + vec2( px.x, 0.0)).rgb);
    float id_u = decode_id(texture(id_tex, UV + vec2(0.0, -px.y)).rgb);
    float id_d = decode_id(texture(id_tex, UV + vec2(0.0,  px.y)).rgb);

    vec3 color = lut_color(id);

    // Province borders: a thin, lighter line so internal divisions stay readable.
    bool province_edge = id_l != id || id_r != id || id_u != id || id_d != id;
    if (province_edge) {
        color *= (1.0 - province_border_darken);
    }

    // Nation borders: thicker/darker than province borders.
    float nat = lut_nation(id);
    bool nation_edge = lut_nation(id_l) != nat || lut_nation(id_r) != nat
                    || lut_nation(id_u) != nat || lut_nation(id_d) != nat;
    if (nation_edge) {
        color *= (1.0 - nation_border_darken);
    }

    // Sea is flat: no province-bordered noise on open water.
    if (id < 0.5) {
        color = lut_color(0.0);
        if (nation_edge) {
            color *= (1.0 - nation_border_darken * 0.7);
        }
    }

    // Hover / selection feedback (CPU-driven uniform, no per-frame texture work):
    // a bright ring outside the province plus a soft fill tint.
    bool hover_ring = hover_id > 0 && ((abs(id_l - float(hover_id)) < 0.5)
                    || (abs(id_r - float(hover_id)) < 0.5)
                    || (abs(id_u - float(hover_id)) < 0.5)
                    || (abs(id_d - float(hover_id)) < 0.5));
    bool selected_ring = selected_id > 0 && ((abs(id_l - float(selected_id)) < 0.5)
                    || (abs(id_r - float(selected_id)) < 0.5)
                    || (abs(id_u - float(selected_id)) < 0.5)
                    || (abs(id_d - float(selected_id)) < 0.5));

    if (abs(id - float(hover_id)) < 0.5 && id > 0.5) {
        color = mix(color, vec3(1.0, 0.97, 0.86), hover_boost);
    }
    if (abs(id - float(selected_id)) < 0.5 && id > 0.5) {
        color = mix(color, vec3(1.0, 0.86, 0.35), selected_boost);
    }
    if (hover_ring) {
        color = mix(color, vec3(1.0, 0.98, 0.90), 0.75);
    }
    if (selected_ring) {
        color = mix(color, vec3(1.0, 0.72, 0.12), 0.90);
    }

    COLOR = vec4(color, 1.0);
}
