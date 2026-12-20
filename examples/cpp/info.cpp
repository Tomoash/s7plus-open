// Prints state, cycle times and the number of variables of a CPU (read only).
//   info <host> <cert-sha256> [variable ...]
#include <iostream>
#include <string>
#include <vector>

#include "s7plus_open.hpp"

int main(int argc, char** argv) {
    if (argc < 3) {
        std::cerr << "usage: info <host> <cert-sha256> [variable ...]\n";
        return 2;
    }
    try {
        std::cout << "version " << s7p::version() << "\n";
        s7p::Client plc(argv[1]);
        plc.connect(argv[2]);
        std::cout << "cpu_state   " << plc.cpu_state() << "\n";
        std::cout << "cycle_times " << plc.cycle_times() << "\n";
        std::vector<std::string> names(argv + 3, argv + argc);
        if (!names.empty()) std::cout << "read        " << plc.read(names) << "\n";
        return 0;
    } catch (const s7p::Error& e) {
        std::cerr << "error: " << e.what() << " (code 0x" << std::hex << e.code() << ", step " << e.step() << ")\n";
        return 1;
    }
}
