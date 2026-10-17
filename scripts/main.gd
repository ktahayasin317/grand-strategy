extends Node2D
## Phase 1 map prototype: renders the province index raster, supports zoom/pan,
## hover tooltips and click selection, and loads the adjacency graph.
##
## Everything on screen is derived from data/map/ — no province names, colours or
## geometry are hardcoded here (spec §4, §7).

const MAP_DIR := "res://data/map/"
const SHADER_PATH := "res://shaders/map.gdshader"

const ZOOM_MIN := 0.18
const ZOOM_MAX := 24.0

var world: WorldMapData
var map_sprite: Sprite2D
var map_material: ShaderMaterial
var camera: Camera2D
var hud_label: Label
var hud_panel: ColorRect
var error_label: Label

var hover_id: int = 0
var selected_id: int = 0
var dragging: bool = false
var drag_button: int = 0

var screenshot_path: String = ""
var screenshot_frame: int = 4
var screenshot_done: bool = false
var fit_requested_zoom: float = 0.0
var start_center := Vector2(-1, -1)
var mouse_warp := Vector2(-1, -1)

var _last_hover := -1


func _ready() -> void:
	world = WorldMapData.new()
	var ok := world.load_all()
	_build_view()
	_build_hud()
	_apply_cli_args()
	if world.width > 0 and world.height > 0:
		camera.position = Vector2(world.width, world.height) * 0.5
		camera.zoom = Vector2.ONE * _fit_zoom()
	if start_center.x >= 0.0:
		camera.position = start_center
	if fit_requested_zoom > 0.0:
		camera.zoom = Vector2.ONE * fit_requested_zoom
	camera.make_current()
	if mouse_warp.x >= 0.0:
		# Deterministic hover state for screenshots and headless-ish verification.
		Input.warp_mouse(mouse_warp)
	if not ok:
		var msg := "MAP DATA ERROR\n" + "\n".join(world.errors)
		push_error(msg)
		if error_label:
			error_label.text = msg
			error_label.visible = true
	else:
		print("[map] %d provinces, %d nations, %d land edges, %d sea links, %dx%d px"
			% [world.province_count, world.country_tags.size(), world.land_edge_count,
			   world.sea_edge_count, world.width, world.height])
	_apply_selection(selected_id)


func _build_view() -> void:
	map_sprite = Sprite2D.new()
	map_sprite.name = "ProvinceIndexMap"
	map_sprite.centered = false
	map_sprite.texture_filter = CanvasItem.TEXTURE_FILTER_NEAREST
	map_sprite.texture = ImageTexture.create_from_image(world.id_image)
	map_material = ShaderMaterial.new()
	map_material.shader = load(SHADER_PATH)
	map_material.set_shader_parameter("id_tex", map_sprite.texture)
	map_material.set_shader_parameter("color_lut",
		ImageTexture.create_from_image(world.palette_image))
	map_material.set_shader_parameter("nation_lut",
		ImageTexture.create_from_image(world.nation_lut_image))
	map_material.set_shader_parameter("lut_width", float(world.lut_width))
	map_material.set_shader_parameter("map_size",
		Vector2(float(world.width), float(world.height)))
	map_material.set_shader_parameter("hover_id", 0)
	map_material.set_shader_parameter("selected_id", 0)
	map_sprite.material = map_material
	add_child(map_sprite)

	camera = Camera2D.new()
	camera.name = "Camera"
	add_child(camera)


func _build_hud() -> void:
	var layer := CanvasLayer.new()
	layer.name = "HUD"
	add_child(layer)

	hud_panel = ColorRect.new()
	hud_panel.color = Color(0.03, 0.04, 0.06, 0.82)
	hud_panel.position = Vector2(16, 16)
	hud_panel.size = Vector2(600, 168)
	hud_panel.mouse_filter = Control.MOUSE_FILTER_IGNORE
	layer.add_child(hud_panel)

	hud_label = Label.new()
	hud_label.position = Vector2(30, 26)
	hud_label.size = Vector2(576, 150)
	hud_label.mouse_filter = Control.MOUSE_FILTER_IGNORE
	hud_label.add_theme_font_size_override("font_size", 15)
	hud_label.add_theme_color_override("font_color", Color(0.90, 0.92, 0.96))
	layer.add_child(hud_label)

	error_label = Label.new()
	error_label.position = Vector2(30, 210)
	error_label.size = Vector2(1100, 300)
	error_label.add_theme_font_size_override("font_size", 16)
	error_label.add_theme_color_override("font_color", Color(1.0, 0.45, 0.40))
	error_label.visible = false
	layer.add_child(error_label)

	_update_hud()


func _fit_zoom() -> float:
	if world.width <= 0 or world.height <= 0:
		return 1.0
	var vp := get_viewport_rect().size
	return minf(vp.x / float(world.width), vp.y / float(world.height)) * 0.98


func _apply_cli_args() -> void:
	for arg in OS.get_cmdline_user_args():
		if arg.begins_with("--screenshot="):
			screenshot_path = arg.substr("--screenshot=".length())
		elif arg.begins_with("--zoom="):
			fit_requested_zoom = arg.substr("--zoom=".length()).to_float()
		elif arg.begins_with("--center="):
			var parts := arg.substr("--center=".length()).split(",")
			if parts.size() >= 2:
				start_center = Vector2(parts[0].to_float(), parts[1].to_float())
		elif arg.begins_with("--select="):
			selected_id = arg.substr("--select=".length()).to_int()
		elif arg.begins_with("--mouse="):
			var mparts := arg.substr("--mouse=".length()).split(",")
			if mparts.size() >= 2:
				mouse_warp = Vector2(mparts[0].to_float(), mparts[1].to_float())
		elif arg.begins_with("--shot-delay="):
			screenshot_frame = maxi(2, arg.substr("--shot-delay=".length()).to_int())
	var env_shot := OS.get_environment("GS_SCREENSHOT")
	if screenshot_path.is_empty() and not env_shot.is_empty():
		screenshot_path = env_shot


# ---------------------------------------------------------------- input

func _unhandled_input(event: InputEvent) -> void:
	if event is InputEventMouseButton:
		var mb := event as InputEventMouseButton
		if mb.button_index == MOUSE_BUTTON_WHEEL_UP and mb.pressed:
			_zoom_at_mouse(1.18)
		elif mb.button_index == MOUSE_BUTTON_WHEEL_DOWN and mb.pressed:
			_zoom_at_mouse(1.0 / 1.18)
		elif mb.button_index == MOUSE_BUTTON_MIDDLE or mb.button_index == MOUSE_BUTTON_RIGHT:
			dragging = mb.pressed
			drag_button = mb.button_index
		elif mb.button_index == MOUSE_BUTTON_LEFT and mb.pressed:
			var pid := _province_under_mouse()
			_apply_selection(pid)
	elif event is InputEventMouseMotion and dragging:
		var mm := event as InputEventMouseMotion
		camera.position -= mm.relative / camera.zoom.x
	elif event is InputEventKey and event.pressed and not event.echo:
		var key := (event as InputEventKey).keycode
		if key == KEY_F:
			camera.position = Vector2(world.width, world.height) * 0.5
			camera.zoom = Vector2.ONE * _fit_zoom()
		elif key == KEY_ESCAPE:
			_apply_selection(0)
		elif key == KEY_EQUAL or key == KEY_KP_ADD:
			_zoom_at_mouse(1.25)
		elif key == KEY_MINUS or key == KEY_KP_SUBTRACT:
			_zoom_at_mouse(1.0 / 1.25)


func _zoom_at_mouse(factor: float) -> void:
	var before := get_global_mouse_position()
	var z := clampf(camera.zoom.x * factor, ZOOM_MIN, ZOOM_MAX)
	camera.zoom = Vector2(z, z)
	var after := get_global_mouse_position()
	camera.position += before - after


func _province_under_mouse() -> int:
	var p := get_global_mouse_position()
	return world.province_at(int(floor(p.x)), int(floor(p.y)))


# ---------------------------------------------------------------- frame

func _process(_delta: float) -> void:
	_clamp_camera()
	var pid := _province_under_mouse()
	if pid != _last_hover:
		_last_hover = pid
		hover_id = maxi(pid, 0)
		if map_material:
			map_material.set_shader_parameter("hover_id", hover_id)
		_update_hud()
	if not screenshot_path.is_empty() and not screenshot_done:
		screenshot_frame -= 1
		if screenshot_frame <= 0:
			screenshot_done = true
			_save_screenshot()


func _clamp_camera() -> void:
	if world.width <= 0:
		return
	var margin := 400.0
	camera.position.x = clampf(camera.position.x, -margin, world.width + margin)
	camera.position.y = clampf(camera.position.y, -margin, world.height + margin)


func _save_screenshot() -> void:
	await RenderingServer.frame_post_draw
	var img := get_viewport().get_texture().get_image()
	var err := img.save_png(screenshot_path)
	print("[map] screenshot -> %s (err=%d)" % [screenshot_path, err])
	get_tree().quit()


# ---------------------------------------------------------------- HUD

func _apply_selection(pid: int) -> void:
	selected_id = maxi(pid, 0)
	if map_material:
		map_material.set_shader_parameter("selected_id", selected_id)
	if selected_id > 0:
		print("[map] selected %s / %s / terrain=%s / neighbours=%d"
			% [world.province_label(selected_id), world.country_label(selected_id),
			   world.terrain_of(selected_id), world.neighbors_of(selected_id).size()])
	_update_hud()


func _update_hud() -> void:
	if hud_label == null or world == null:
		return
	var lines: PackedStringArray = []
	lines.append("GRAND STRATEGY — map prototype (Phase 1)")
	lines.append("%d provinces · %d nations · %d land edges · %d sea links"
		% [world.province_count, world.country_tags.size(), world.land_edge_count,
		   world.sea_edge_count])
	lines.append("")
	if hover_id > 0:
		lines.append("HOVER   %s" % world.province_label(hover_id))
		lines.append("        %s · %s · %d land / %d sea neighbours"
			% [world.country_label(hover_id), world.terrain_of(hover_id),
			   world.neighbors_of(hover_id).size(), world.sea_links_of(hover_id).size()])
	else:
		lines.append("HOVER   — (move the cursor over a province)")
	if selected_id > 0:
		lines.append("SELECT  %s" % world.province_label(selected_id))
		lines.append("        %s · %s" % [world.country_label(selected_id),
			world.terrain_of(selected_id)])
	else:
		lines.append("SELECT  — (left click a province)")
	lines.append("")
	lines.append("wheel zoom · right-drag pan · F fit · Esc deselect · zoom %.3f"
		% camera.zoom.x)
	hud_label.text = "\n".join(lines)
