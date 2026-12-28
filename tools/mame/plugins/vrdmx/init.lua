-- VRDMX input link.
--
-- Listens on 127.0.0.1:25731. The Unity app connects and sends one line per change (and a keep-alive every
-- 100 ms): a decimal number whose bits are the pressed inputs. Each frame the plugin presses or releases the
-- matching MAME input fields, the same way the bundled inputmacro plugin does. Inputs that are not pressed are
-- handed back to normal input, so the keyboard keeps working.
--
-- Bits, 9 per player (player 2 = player 1 bit + 9):
--   0 D-Sensor U L    1 D-Sensor U R
--   2 D-Sensor D0 L   3 D-Sensor D0 R
--   4 D-Sensor D1 L   5 D-Sensor D1 R
--   6 Select L        7 Select R        8 Start
-- then the cabinet's own inputs:
--   18 Test (service mode switch)       19 Service (service coin)
--   20 Coin 1                            21 Coin 2
--
-- It works only in Dance Maniax, which it knows by its sensor inputs (no other MAME driver has them). In any other
-- game it opens no port, presses nothing and does no work per frame.
--
-- On start it writes the input fields it found to plugins/vrdmx/fields.txt, to check the names.
--
-- In the other direction it sends the machine's lamp outputs back to the app, one line per change:
-- "L <output name> <value>". The output names it found are written to plugins/vrdmx/outputs.txt.
-- It also sends the frame number every frame ("F <n>") and records MAME's own video on request (see
-- handle_command), so a motion log made by the app can be replayed in sync with the game video.

local exports = {
	name = "vrdmx",
	version = "0.4.1",
	description = "VRDMX input link",
	license = "MIT",
	author = { name = "VRDanceManiax" } }

local vrdmx = exports

local PORT = 25731
local SENSOR_NAMES = {
	["D-Sensor U L"] = 0, ["D-Sensor U R"] = 1,
	["D-Sensor D0 L"] = 2, ["D-Sensor D0 R"] = 3,
	["D-Sensor D1 L"] = 4, ["D-Sensor D1 R"] = 5 }

local reset_subscription, frame_subscription, stop_subscription

-- Compatibility. The plugin needs the Lua API of MAME 0.254 or newer (machine notifiers; I/O port field
-- set_value/clear_value). Tested with MAME 0.289 (arcade64 0.289.7). Without the required functions it prints
-- an error and stays off; optional parts (sync mark, screen pixels, MAME's own recording) are dropped one by
-- one, and the app is told which ones work ("V" line, see send_outputs).
local MIN_MAME = "0.254"

local function has(t, key)
	local ok, v = pcall(function () return t[key] end)
	return ok and v ~= nil
end

function vrdmx.startplugin()
	local mame_version = has(emu, "app_version") and emu.app_version() or "?"
	local missing = {}
	for _, name in ipairs({ "add_machine_reset_notifier", "add_machine_frame_notifier",
	                        "add_machine_stop_notifier", "file" }) do
		if not has(emu, name) then table.insert(missing, "emu." .. name) end
	end
	if #missing > 0 then
		emu.print_error(string.format("vrdmx: this MAME (%s) is too old for the plugin, which needs MAME %s or newer " ..
			"(missing %s). The plugin stays off.", mame_version, MIN_MAME, table.concat(missing, ", ")))
		return
	end
	local can_draw = has(emu, "register_frame_done")       -- sync mark and screen pixels run after each frame

	local socket = nil
	local fields = {}       -- bit -> ioport field
	local buffer = ""
	local state = 0
	local active = false    -- true while the running game is Dance Maniax
	local ok, plugin_dir = pcall(function () return manager.plugins["vrdmx"].directory end)
	if not ok or not plugin_dir then plugin_dir = "plugins/vrdmx" end

	-- finds the inputs to press; returns whether this game is Dance Maniax
	local function find_fields()
		fields = {}
		local log = {}
		local is_dmx = false
		for tag, port in pairs(manager.machine.ioport.ports) do
			-- port.fields is keyed by name, so 1P and 2P inputs with the same name in one port would collapse into
			-- one entry. Walk the port bit by bit instead and collect every distinct field.
			local seen, list = {}, {}
			for b = 0, 31 do
				local field = port:field(1 << b)
				if field and not seen[field] then
					seen[field] = true
					table.insert(list, field)
				end
			end
			for _, field in ipairs(list) do
				local name = field.name
				local base = field.player * 9
				table.insert(log, string.format("%s | %s | player %d", tag, name, field.player + 1))
				local bit = SENSOR_NAMES[name]
				local lower = name:lower()
				-- MAME names the service mode switch "Service Mode" and the service coin "Service 1"; some drivers
				-- call the switch "Test" (fields.txt lists what this machine has)
				if lower == "service mode" or lower == "test" or lower:find("test switch", 1, true) then
					fields[18] = field
				elseif lower == "service" or lower:find("^service %d") then
					fields[19] = field
				elseif lower == "coin 1" then
					fields[20] = field
				elseif lower == "coin 2" then
					fields[21] = field
				elseif bit then
					is_dmx = true
					fields[base + bit] = field
				elseif name:find("Select L", 1, true) then
					fields[base + 6] = field
				elseif name:find("Select R", 1, true) then
					fields[base + 7] = field
				elseif name:find("Start", 1, true) and not name:find("Select", 1, true) then
					-- "1 Player Start" / "2 Players Start": take the player from the name
					local n = tonumber(name:match("^(%d)"))
					if n then fields[(n - 1) * 9 + 8] = field end
				end
			end
		end
		if not is_dmx then
			fields = {}
			return false
		end
		table.sort(log)
		local f = io.open(plugin_dir .. "/fields.txt", "w")
		if f then
			f:write(table.concat(log, "\n"), "\n")
			f:close()
		end
		local count = 0
		for _, field in pairs(fields) do
			count = count + 1
			if not has(field, "set_value") or not has(field, "clear_value") then
				emu.print_error(string.format("vrdmx: this MAME (%s) cannot press inputs from Lua (field:set_value); " ..
					"the plugin needs MAME %s or newer", mame_version, MIN_MAME))
				fields = {}
				count = 0
				break
			end
		end
		emu.print_info(string.format("vrdmx %s on MAME %s: %d inputs mapped, listening on 127.0.0.1:%d",
			exports.version, mame_version, count, PORT))
		return true
	end

	local last_data = 0
	local function now() return manager.machine.time.seconds end
	local pix_on, pix_socket = false, nil      -- screen pixels for the app (see send_pixels)
	local stop_sound                           -- defined with the sound recording below

	local function open_socket()
		if socket then return end
		local ok, err = pcall(function ()
			socket = emu.file("", 7)
			socket:open("socket.127.0.0.1:" .. PORT)
		end)
		if not ok then
			socket = nil
			emu.print_error("vrdmx: could not listen on port " .. PORT .. ": " .. tostring(err))
		end
		last_data = now()
	end

	-- The app sends a keep-alive every 0.1 s. If nothing arrives for 2 s (the app stopped or crashed), drop the
	-- socket and listen again, so the next connection from the app is picked up without restarting MAME.
	local function reopen_if_silent()
		if socket and now() - last_data > 2.0 then
			socket = nil
			pix_on, pix_socket = false, nil   -- the app asks again after it reconnects
			stop_sound()
			collectgarbage()                  -- closes both sockets
			state = 0
			open_socket()
		end
	end

	-- Lamp outputs. The Lua output manager cannot list outputs, so they are read through output proxies on the
	-- driver device: first from the device's own output list (device.outputs), and if that is not available,
	-- from the names the ksys573 driver uses for Dance Maniax (dmx_output_callback / dmx_lamps_b*).
	-- Changes go back to the app as lines "L <name> <value>"; every second all of them are sent again, so a
	-- freshly connected app gets the full picture.
	local KNOWN = { "yellow spot light", "blue spot light", "pink spot light", "spot left", "spot right",
		"lamp0", "lamp1", "left 1p", "left 2p", "right 1p", "right 2p" }
	for i = 0, 11 do
		table.insert(KNOWN, "blue io " .. i)
		table.insert(KNOWN, "red io " .. i)
	end

	local outputs = {}          -- name -> last sent value
	local output_names = {}     -- sorted list, for outputs.txt
	local readers = {}          -- name -> function returning the value
	local next_scan, next_full = 0, 0
	local scanned_once = false

	local function write_outputs_file(names, note)
		local f = io.open(plugin_dir .. "/outputs.txt", "w")
		if f then
			f:write("# ", note, "\n")
			if #names > 0 then f:write(table.concat(names, "\n"), "\n") end
			f:close()
		end
	end

	local function scan_outputs()
		local root = manager.machine.devices[":"]
		local found, how = {}, ""

		-- 1) the device's own output list
		local ok, err = pcall(function ()
			for k, v in pairs(root.outputs) do
				local proxy = v
				local name = type(k) == "string" and k or (proxy and proxy.name)
				if name and proxy then found[name] = function () return proxy:get() end end
			end
		end)
		local n = 0
		for _ in pairs(found) do n = n + 1 end
		how = ok and string.format("device.outputs: %d", n) or ("device.outputs failed: " .. tostring(err))

		-- 2) the known names, through output proxies (or the old output manager as a last resort)
		if n == 0 then
			for _, name in ipairs(KNOWN) do
				local pok, proxy = pcall(function () return root:output(name) end)
				if pok and proxy then
					local eok, exists = pcall(function () return proxy.exists end)
					if eok and exists then
						found[name] = function () return proxy:get() end
						n = n + 1
					end
				end
			end
			how = how .. string.format("; known names via proxy: %d", n)
		end
		-- 3) last resort: the deprecated output manager (prints a warning when used)
		if n == 0 then
			local out = manager.machine.output
			for _, name in ipairs(KNOWN) do
				found[name] = function () return out:get_value(name) end
			end
			how = how .. "; known names via output:get_value"
		end

		local names = {}
		for name in pairs(found) do table.insert(names, name) end
		table.sort(names)
		if #names ~= #output_names or not scanned_once then
			scanned_once = true
			output_names = names
			readers = found
			for _, name in ipairs(names) do
				if outputs[name] == nil then outputs[name] = false end   -- false: not sent yet
			end
			write_outputs_file(names, string.format("%d outputs (%s)", #names, how))
		end
	end

	-- Recording support. Every frame the app gets "F <frame>" (frames counted since the machine started), so its
	-- motion log can be matched to the game video frame by frame. The app can ask MAME to record its own screen and
	-- sound to an AVI in the snapshot folder: "REC START <name>.avi" / "REC STOP"; the replies are
	-- "R <frame> <name>" (recording starts with the next frame), "S <frame>" (stopped) or "E <message>".
	local frame_count = 0
	local recording = false
	-- sync mark: "MARK" draws a 4x4 grid of black and white cells in the top-left corner of the screen for
	-- MARK_FRAMES frames and replies "M <frame>" with the first of them, so a screen capture can be lined up
	-- with the app's motion log. The grid covers whatever the game shows there:
	--   top row: white, black, white, black (marks the grid as a sync mark)
	--   rows 2-4: the low 12 bits of this frame's number, row by row, left to right, most significant first
	--             (white = 1)
	-- so every captured mark frame tells its own MAME frame, even if the capture missed the first ones.
	local MARK_FRAMES, MARK_CELLS = 8, 4
	local mark_left, mark_first = 0, -1

	local function send_line(text)
		if socket then pcall(function () socket:write(text .. "\n") end) end
	end

	local function draw_mark()
		if mark_left <= 0 then return end
		local scr
		for _, s in pairs(manager.machine.screens) do scr = s; break end
		if not scr then mark_left = 0; return end
		local code = frame_count & 0xfff
		local ok = pcall(function ()
			local w, h = scr.width, scr.height
			local size = math.max(16, math.floor(math.min(w, h) / 6))
			local cell = size / MARK_CELLS
			scr:draw_box(0, 0, size, size, 0xff000000, 0xff000000)
			for cy = 0, MARK_CELLS - 1 do
				for cx = 0, MARK_CELLS - 1 do
					local white
					if cy == 0 then
						white = cx % 2 == 0
					else
						local bit = 11 - ((cy - 1) * MARK_CELLS + cx)
						white = (code >> bit) & 1 == 1
					end
					if white then
						scr:draw_box(cx * cell, cy * cell, (cx + 1) * cell, (cy + 1) * cell, 0xffffffff, 0xffffffff)
					end
				end
			end
		end)
		if mark_first < 0 then
			mark_first = frame_count
			send_line(ok and string.format("M %d", frame_count) or "E mark draw failed")
		end
		mark_left = mark_left - 1
	end

	-- Screen pixels for the app, a direct alternative to capturing the MAME window: "PIX ON" / "PIX OFF".
	-- While on, every frame's screen goes out on PIX_PORT, a second listening socket (so the input link stays
	-- light): a 20-byte header ("VDPX", then the frame number, width, height and byte count as little-endian
	-- uint32), then the pixels, 32 bits each (B, G, R, A in memory), top row first. Measured on the user's PC
	-- (2026-12-17): about 0.6 ms per frame including the send.
	-- "PIX ON 2" asks for the header "VDP2", the same with MAME's clock (seconds, little-endian double) after it:
	-- the screen's refresh rate changes with its mode, so frame numbers alone do not tell the time.
	local PIX_PORT = PORT + 1
	local pix_time = false

	local function send_pixels()
		if not pix_on then return end
		if not pix_socket then
			local ok, err = pcall(function ()
				pix_socket = emu.file("", 7)
				pix_socket:open("socket.127.0.0.1:" .. PIX_PORT)
			end)
			if not ok then
				pix_socket, pix_on = nil, false
				send_line("E pixels: could not listen on port " .. PIX_PORT .. ": " .. tostring(err))
				return
			end
		end
		pcall(function ()
			pix_socket:read(1)             -- a listening socket accepts the app's connection on read
			-- the video snapshot is the frame just finished; screen:pixels() still holds the one before it
			-- (checked 2026-12-17: 328 of 334 changing frames), which put this a frame behind window capture
			local video = manager.machine.video
			local w, h = video:snapshot_size()
			local px = video:snapshot_pixels()
			if not px or #px ~= w * h * 4 then return end
			pix_socket:write(string.pack("<c4I4I4I4I4", pix_time and "VDP2" or "VDPX", frame_count, w, h, #px) ..
				(pix_time and string.pack("<d", manager.machine.time:as_double()) or ""))
			pix_socket:write(px)
		end)
	end

	-- which optional parts work in this MAME (checked once the machine is running)
	local feature_list
	local function features()
		if feature_list then return feature_list end
		local list = {}
		local video = manager.machine.video
		if can_draw then table.insert(list, "mark") end
		if can_draw and has(video, "snapshot_pixels") and has(video, "snapshot_size") then table.insert(list, "pixels") end
		if has(video, "begin_recording") then table.insert(list, "record") end
		if has(manager.machine.sound, "start_recording") then table.insert(list, "sound") end
		feature_list = #list > 0 and table.concat(list, ",") or "-"
		return feature_list
	end

	-- Sound for the app's own video of the game (the picture comes with the screen pixels): "SND START" writes the
	-- sound to sound.wav in the plugin's folder, which the app reads while it grows. The reply "W <frame> <time>
	-- <full path>" gives the frame and MAME's clock (s) at which the sound starts; "SND STOP" closes the file and replies "X <frame>".
	local sound_on = false

	function stop_sound()
		if sound_on then pcall(function () manager.machine.sound:stop_recording() end) end
		sound_on = false
	end

	local function start_sound()
		stop_sound()
		local path = plugin_dir .. "/sound.wav"
		local ok, err = pcall(function ()
			if not path:match("^%a:") and not path:match("^[/\\]") then
				path = require("lfs").currentdir() .. "/" .. path
			end
			os.remove(path)
			sound_on = manager.machine.sound:start_recording(path)
		end)
		if ok and sound_on then send_line(string.format("W %d %.6f %s", frame_count, manager.machine.time:as_double(), path))
		else send_line("E sound: " .. tostring(err or "could not write " .. path)) end
	end

	local function handle_command(line)
		if line == "SND START" then start_sound(); return end
		if line == "SND STOP" then stop_sound(); send_line("X " .. frame_count); return end
		if line == "MARK" then
			mark_left, mark_first = MARK_FRAMES, -1
			return
		end
		-- a listening socket takes one connection and stays dead after it closes, so every "PIX ON" (the app
		-- sends it only while it is not connected) starts a fresh one, and "PIX OFF" drops it
		if line == "PIX ON" or line == "PIX ON 2" then pix_time = line ~= "PIX ON"; pix_on, pix_socket = true, nil; collectgarbage(); return end
		if line == "PIX OFF" then pix_on, pix_socket = false, nil; collectgarbage(); return end
		local name = line:match("^REC START ([%w_%-%.]+)$")
		if name then
			if recording then pcall(function () manager.machine.video:end_recording() end) end
			local ok, err = pcall(function () manager.machine.video:begin_recording(name, "avi") end)
			recording = ok
			send_line(ok and string.format("R %d %s", frame_count, name) or ("E " .. tostring(err)))
		elseif line == "REC STOP" then
			if recording then pcall(function () manager.machine.video:end_recording() end) end
			recording = false
			send_line(string.format("S %d", frame_count))
		end
	end

	local function send_outputs()
		if not socket then return end
		send_line("F " .. frame_count)
		local t = now()
		if t >= next_scan then
			next_scan = t + 2.0
			local ok, err = pcall(scan_outputs)
			if not ok and not scanned_once then
				scanned_once = true
				write_outputs_file({}, "scan failed: " .. tostring(err))
			end
		end
		local full = t >= next_full
		if full then
			next_full = t + 1.0
			-- tells the app the plugin version, the MAME version and which optional parts work here
			send_line(string.format("V %s %s %s", exports.version, features(), mame_version))   -- MAME's may have spaces
		end
		local lines = {}
		for _, name in ipairs(output_names) do
			local rok, v = pcall(readers[name])
			if not rok then v = 0 end
			v = math.tointeger(v) or v
			if full or outputs[name] ~= v then
				outputs[name] = v
				table.insert(lines, "L " .. name .. " " .. tostring(v) .. "\n")
			end
		end
		if #lines > 0 then
			pcall(function () socket:write(table.concat(lines)) end)
		end
	end

	reset_subscription = emu.add_machine_reset_notifier(function ()
		active = find_fields()
		if not active then return end
		open_socket()
		outputs, output_names, readers, next_scan, next_full, scanned_once = {}, {}, {}, 0, 0, false
	end)

	-- The inputs are read and pressed in the periodic callback, not in the frame notifier: MAME runs it once per
	-- frame after its speed throttle, just before it latches the inputs for the next frame. The latching is a frame
	-- notifier too, registered before this plugin's, so a press made in ours waited one more frame (measured
	-- 2026-12-29: 75 ms from input to picture, 59 ms this way). Commands wait for the frame notifier, so their
	-- replies carry the same frame numbers as before.
	local pressed_since_frame, commands = 0, {}

	local function apply_inputs()
		if not active then return end
		-- every input pressed at any point since the last frame counts as pressed for this frame, so a quick
		-- tap that starts and ends between two MAME frames is not lost
		if socket then
			local data = socket:read(512)
			if data and #data > 0 then
				last_data = now()
				buffer = buffer .. data
				for line in buffer:gmatch("([^\n]*)\n") do
					local v = tonumber(line)
					if v then
						state = math.tointeger(v) or 0
						pressed_since_frame = pressed_since_frame | state
					elseif line:sub(1, 4) == "REC " or line:sub(1, 4) == "PIX " or line:sub(1, 4) == "SND " or line == "MARK" then
						table.insert(commands, line)
					end
				end
				buffer = buffer:match("[^\n]*$") or ""
			end
			reopen_if_silent()
		elseif now() - last_data > 2.0 then
			open_socket()            -- listening failed earlier: try again every 2 s
		end
		local applied = state | pressed_since_frame
		for bit, field in pairs(fields) do
			if (applied >> bit) & 1 == 1 then
				field:set_value(1)
			else
				field:clear_value()
			end
		end
	end
	emu.register_periodic(apply_inputs)

	frame_subscription = emu.add_machine_frame_notifier(function ()
		if not active then return end
		frame_count = frame_count + 1
		pressed_since_frame = 0
		local list = commands
		commands = {}
		for _, line in ipairs(list) do handle_command(line) end
		send_outputs()
	end)

	-- screen drawing has to happen in a frame-done callback (as the bundled cheat and timecode plugins do);
	-- boxes drawn in the frame notifier are cleared before the screen is rendered
	if can_draw then
		emu.register_frame_done(draw_mark)
		emu.register_frame_done(send_pixels)
	else
		emu.print_warning("vrdmx: emu.register_frame_done is missing: no sync mark and no screen pixels for the app")
	end

	stop_subscription = emu.add_machine_stop_notifier(function ()
		if recording then pcall(function () manager.machine.video:end_recording() end) end
		recording = false
		stop_sound()
		active = false
		for _, field in pairs(fields) do field:clear_value() end
		fields = {}
		state = 0
		socket, buffer = nil, ""
		pix_on, pix_socket = false, nil
		last_data = 0             -- the next machine's clock starts at 0 again
		collectgarbage()          -- closes both sockets now: after a hard reset the old one would still take the app's connection
	end)
end

return exports
