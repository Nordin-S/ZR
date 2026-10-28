CXXFLAGS ?= -O2 -g
# -fno-gnu-unique: inline globals (ours and Hyprland's headers') would otherwise make the library undeletable, so
# `plugin unload` + `plugin load` of a rebuilt .so silently keeps running the old code.
# -isystem so warnings inside Hyprland's headers don't drown out ours.
CXXFLAGS += -std=c++2c -fPIC -fno-gnu-unique -Wall -Wextra $(patsubst -I%,-isystem %,$(shell pkg-config --cflags hyprland pixman-1 libdrm))

build/zr-hypr.so: main.cpp
	@mkdir -p build
	$(CXX) $(CXXFLAGS) -shared $< -o $@

clean:
	rm -rf build

.PHONY: clean
