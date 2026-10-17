class_name WorldMapData
extends RefCounted
## Loads everything the map view needs from data/map/ and exposes it to the view layer.
##
## Data -> systems -> UI, one direction only: this class never mutates simulation state and
## the view only reads from it. Province identity is the integer id; names are labels.

const MAP_DIR := "res://data/map/"

var meta: Dictionary = {}
var width: int = 0
var height: int = 0
var province_count: int = 0
var sea_id: int = 0
var sea_color: Color = Color(0.173, 0.337, 0.549)

var province_name := PackedStringArray()
var province_local_name := PackedStringArray()
var province_country := PackedStringArray()
var province_terrain := PackedStringArray()
var province_is_land := PackedByteArray()

var country_name: Dictionary = {}
var country_color: Dictionary = {}
var country_ideology: Dictionary = {}
var country_ordinal: Dictionary = {}
var country_tags := PackedStringArray()

var id_image: Image                     # raw provinces.bmp, used for CPU picking
var palette_image: Image                # province id -> rendered RGB (nation colour + shading)
var nation_lut_image: Image             # province id -> nation ordinal (R channel)
var lut_width: int = 1

var land_neighbors: Dictionary = {}     # province id -> PackedInt32Array
var sea_links: Dictionary = {}          # province id -> PackedInt32Array (straits / crossings)
var land_edge_count: int = 0
var sea_edge_count: int = 0

var errors := PackedStringArray()


func load_all() -> bool:
	errors.clear()
	if not _load_meta():
		return false
	if not _load_raster():
		return false
	if not _load_definition():
		return false
	if not _load_nations():
		return false
	if not _load_adjacency():
		return false
	_build_lookup_textures()
	return errors.is_empty()


# ---------------------------------------------------------------- loading

func _load_meta() -> bool:
	var f := FileAccess.open(MAP_DIR + "map_meta.json", FileAccess.READ)
	if f == null:
		errors.append("missing data/map/map_meta.json (run tools/mapgen/build_map.py)")
		return false
	var parsed: Variant = JSON.parse_string(f.get_as_text())
	f.close()
	if typeof(parsed) != TYPE_DICTIONARY:
		errors.append("map_meta.json is not valid JSON")
		return false
	meta = parsed
	var m: Dictionary = meta.get("map", {})
	width = int(m.get("width", 0))
	height = int(m.get("height", 0))
	sea_id = int(m.get("sea_province_id", 0))
	lut_width = int(meta.get("counts", {}).get("provinces", 0)) + 1
	var sc: Variant = meta.get("sea_color", null)
	if typeof(sc) == TYPE_ARRAY and (sc as Array).size() >= 3:
		sea_color = Color8(int(sc[0]), int(sc[1]), int(sc[2]))
	if width <= 0 or height <= 0:
		errors.append("map_meta.json has no valid map dimensions")
		return false
	return true


func _load_raster() -> bool:
	id_image = Image.load_from_file(MAP_DIR + "provinces.bmp")
	if id_image == null or id_image.is_empty():
		errors.append("could not load data/map/provinces.bmp")
		id_image = null
		return false
	if id_image.get_width() != width or id_image.get_height() != height:
		errors.append("provinces.bmp size mismatch with map_meta.json")
		return false
	return true


func _load_definition() -> bool:
	var rows := _read_csv(MAP_DIR + "definition.csv")
	if rows.size() < 2:
		errors.append("definition.csv is empty or missing")
		return false
	var header: PackedStringArray = rows[0]
	var col := _column_map(header)
	for required in ["id", "name", "terrain", "country"]:
		if not col.has(required):
			errors.append("definition.csv missing column '%s'" % required)
			return false
	province_count = int(meta.get("counts", {}).get("provinces", 0))
	province_name.resize(province_count + 1)
	province_local_name.resize(province_count + 1)
	province_country.resize(province_count + 1)
	province_terrain.resize(province_count + 1)
	province_is_land.resize(province_count + 1)
	province_is_land.fill(0)
	for i in range(1, rows.size()):
		var row: PackedStringArray = rows[i]
		var id := int(_field(row, col, "id", str(sea_id)))
		if id <= 0 or id > province_count:
			continue
		province_name[id] = _field(row, col, "name", "")
		province_local_name[id] = _field(row, col, "local_name", "")
		province_country[id] = _field(row, col, "country", "")
		province_terrain[id] = _field(row, col, "terrain", "plains")
		province_is_land[id] = 1
	return true


func _load_nations() -> bool:
	var rows := _read_csv(MAP_DIR + "nations.csv")
	if rows.size() < 2:
		errors.append("nations.csv is empty or missing")
		return false
	var header: PackedStringArray = rows[0]
	var col := _column_map(header)
	for required in ["tag", "name", "color_r", "color_g", "color_b"]:
		if not col.has(required):
			errors.append("nations.csv missing column '%s'" % required)
			return false
	var ordinal := 0
	for i in range(1, rows.size()):
		var row: PackedStringArray = rows[i]
		var tag := _field(row, col, "tag", "")
		if tag.is_empty():
			continue
		ordinal += 1
		country_tags.append(tag)
		country_ordinal[tag] = ordinal
		country_name[tag] = _field(row, col, "name", tag)
		country_ideology[tag] = _field(row, col, "ideology", "neutral")
		country_color[tag] = Color8(
			clampi(int(_field(row, col, "color_r", "128")), 0, 255),
			clampi(int(_field(row, col, "color_g", "128")), 0, 255),
			clampi(int(_field(row, col, "color_b", "128")), 0, 255))
	return true


func _load_adjacency() -> bool:
	var rows := _read_csv(MAP_DIR + "land_adjacency.csv")
	if rows.size() < 2:
		errors.append("land_adjacency.csv is empty or missing")
		return false
	var col := _column_map(rows[0])
	var acc: Dictionary = {}
	for i in range(1, rows.size()):
		var row: PackedStringArray = rows[i]
		var a := int(_field(row, col, "a", "0"))
		var b := int(_field(row, col, "b", "0"))
		if a <= 0 or b <= 0 or a == b:
			continue
		_add_neighbor(acc, a, b)
		_add_neighbor(acc, b, a)
		land_edge_count += 1
	for id: int in acc:
		var packed := PackedInt32Array(acc[id])
		packed.sort()
		land_neighbors[id] = packed

	var rows2 := _read_csv(MAP_DIR + "adjacencies.csv")
	if rows2.size() >= 2:
		var col2 := _column_map(rows2[0])
		var acc2: Dictionary = {}
		for i in range(1, rows2.size()):
			var row: PackedStringArray = rows2[i]
			var a := int(_field(row, col2, "a", "0"))
			var b := int(_field(row, col2, "b", "0"))
			if a <= 0 or b <= 0 or a == b:
				continue
			_add_neighbor(acc2, a, b)
			_add_neighbor(acc2, b, a)
			sea_edge_count += 1
		for id: int in acc2:
			var packed2 := PackedInt32Array(acc2[id])
			packed2.sort()
			sea_links[id] = packed2
	return true


func _add_neighbor(acc: Dictionary, a: int, b: int) -> void:
	if not acc.has(a):
		acc[a] = []
	(acc[a] as Array).append(b)


# ---------------------------------------------------------------- derived lookup textures

func _build_lookup_textures() -> void:
	palette_image = Image.create(lut_width, 1, false, Image.FORMAT_RGB8)
	nation_lut_image = Image.create(lut_width, 1, false, Image.FORMAT_RGB8)
	palette_image.set_pixel(0, 0, sea_color)
	nation_lut_image.set_pixel(0, 0, Color(0, 0, 0))
	for pid in range(1, province_count + 1):
		var color := province_render_color(pid)
		palette_image.set_pixel(pid, 0, color)
		var tag: String = province_country[pid]
		var ord_i := int(country_ordinal.get(tag, 0))
		var c := float(clampi(ord_i, 0, 255)) / 255.0
		nation_lut_image.set_pixel(pid, 0, Color(c, c, c))


func province_render_color(pid: int) -> Color:
	var tag: String = province_country[pid] if pid < province_country.size() else ""
	var base: Color = country_color.get(tag, Color(0.5, 0.5, 0.5))
	# Deterministic per-province shading so province borders are visible inside one nation.
	# (Replaced later by the flag-blending pipeline, spec §4.3.)
	var jitter := float(((pid * 2654435761) % 17) - 8) / 255.0
	return Color(
		clampf(base.r + jitter, 0.0, 1.0),
		clampf(base.g + jitter, 0.0, 1.0),
		clampf(base.b + jitter, 0.0, 1.0))


# ---------------------------------------------------------------- queries

## Province id at map pixel (x, y); -1 when outside the map.
func province_at(x: int, y: int) -> int:
	if id_image == null or x < 0 or y < 0 or x >= width or y >= height:
		return -1
	var c := id_image.get_pixel(x, y)
	return int(round(c.r * 255.0)) * 65536 + int(round(c.g * 255.0)) * 256 + int(round(c.b * 255.0))


func province_label(pid: int) -> String:
	if pid <= 0 or pid >= province_name.size():
		return "sea"
	return "%s (id %d)" % [province_name[pid], pid]


func country_label(pid: int) -> String:
	if pid <= 0 or pid >= province_country.size():
		return "&mdash;"
	var tag: String = province_country[pid]
	return "%s [%s]" % [country_name.get(tag, tag), tag]


func neighbors_of(pid: int) -> PackedInt32Array:
	return land_neighbors.get(pid, PackedInt32Array())


func sea_links_of(pid: int) -> PackedInt32Array:
	return sea_links.get(pid, PackedInt32Array())


func terrain_of(pid: int) -> String:
	if pid <= 0 or pid >= province_terrain.size():
		return "sea"
	return province_terrain[pid]


# ---------------------------------------------------------------- helpers

func _read_csv(path: String) -> Array:
	var rows: Array = []
	var f := FileAccess.open(path, FileAccess.READ)
	if f == null:
		return rows
	while not f.eof_reached():
		var line := f.get_line()
		if line.strip_edges().is_empty():
			continue
		rows.append(line.split(";", true))
	f.close()
	return rows


func _column_map(header: PackedStringArray) -> Dictionary:
	var col: Dictionary = {}
	for i in range(header.size()):
		col[header[i].strip_edges()] = i
	return col


func _field(row: PackedStringArray, col: Dictionary, name: String, fallback: String) -> String:
	var idx: int = col.get(name, -1)
	if idx < 0 or idx >= row.size():
		return fallback
	return row[idx].strip_edges()
