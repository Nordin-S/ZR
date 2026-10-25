CXXFLAGS ?= -O2 -g
# -isystem so warnings inside Hyprland's headers don't drown out ours.
CXXFLAGS += -std=c++2c -fPIC -Wall -Wextra $(patsubst -I%,-isystem %,$(shell pkg-config --cflags hyprland pixman-1 libdrm))

build/zr-hypr.so: main.cpp
	@mkdir -p build
	$(CXX) $(CXXFLAGS) -shared $< -o $@

clean:
	rm -rf build

.PHONY: clean
