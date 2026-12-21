// s7plus-open - C++17 wrapper of the C interface (header only). LGPL-3.0-or-later, see LICENSE.
// Results are the JSON documents of the C interface as std::string; parse them with the JSON library you use
// (e.g. nlohmann::json::parse). Errors are thrown as s7p::Error.
//
//   s7p::Client plc("192.168.0.1");
//   plc.connect("AA:BB:...");                       // fingerprint from s7p::certificate(), checked in TIA Portal
//   std::string state = plc.cpu_state();             // {"mode":"run","raw":3,"verified":true}
//   std::string values = plc.read({"MyDb.Counter", "IArea.Start"});
#ifndef S7PLUS_OPEN_HPP
#define S7PLUS_OPEN_HPP

#include "s7plus_open.h"

#include <cstdint>
#include <cstdlib>
#include <initializer_list>
#include <stdexcept>
#include <string>
#include <vector>

namespace s7p {

class Error : public std::runtime_error {
public:
    Error(const std::string& message, long code, std::string step)
        : std::runtime_error(message), code_(code), step_(std::move(step)) {}
    long code() const noexcept { return code_; }
    const std::string& step() const noexcept { return step_; }
private:
    long code_;
    std::string step_;
};

namespace detail {

// tiny reader for the envelope only: {"ok":true|false,"result":...} / {"ok":false,"error":"..","code":n,"step":".."}
inline std::string string_field(const std::string& j, const char* key) {
    std::string k = std::string("\"") + key + "\":\"";
    auto p = j.find(k);
    if (p == std::string::npos) return {};
    std::string out;
    for (p += k.size(); p < j.size() && j[p] != '"'; ++p) {
        if (j[p] == '\\' && p + 1 < j.size()) {
            ++p;
            if (j[p] == 'u' && p + 4 < j.size()) { out += '?'; p += 4; continue; }   // non-ASCII in error texts
            out += j[p] == 'n' ? '\n' : j[p];
        } else {
            out += j[p];
        }
    }
    return out;
}

inline long number_field(const std::string& j, const char* key) {
    std::string k = std::string("\"") + key + "\":";
    auto p = j.find(k);
    return p == std::string::npos ? 0 : std::strtol(j.c_str() + p + k.size(), nullptr, 10);
}

// takes ownership of the C result, returns the "result" part or throws
inline std::string take(char* raw) {
    if (!raw) throw Error("no answer from the native library", 0, {});
    std::string j(raw);
    s7p_free(raw);
    if (j.rfind("{\"ok\":true,\"result\":", 0) == 0) return j.substr(20, j.size() - 21);
    throw Error(string_field(j, "error"), number_field(j, "code"), string_field(j, "step"));
}

inline std::string json_array(const std::vector<std::string>& items) {
    std::string s = "[";
    for (size_t i = 0; i < items.size(); ++i) {
        if (i) s += ',';
        s += '"';
        for (char c : items[i]) {
            if (c == '"' || c == '\\') s += '\\';
            s += c;
        }
        s += '"';
    }
    return s + "]";
}

}  // namespace detail

inline std::string version() { return detail::take(s7p_version()); }

/// TLS handshake only: certificate of the CPU as JSON {sha256, subject, ...}.
inline std::string certificate(const std::string& host, int port = 102, int timeout_ms = 5000) {
    return detail::take(s7p_certificate(host.c_str(), port, timeout_ms));
}

/// One connection. Move-only.
class Client {
public:
    explicit Client(const std::string& host, int port = 102, int timeout_ms = 5000)
        : h_(s7p_open(host.c_str(), port, timeout_ms)) {
        if (!h_) throw Error("could not create the client", 0, {});
    }
    ~Client() { if (h_) s7p_close(h_); }
    Client(const Client&) = delete;
    Client& operator=(const Client&) = delete;
    Client(Client&& o) noexcept : h_(o.h_) { o.h_ = 0; }
    Client& operator=(Client&& o) noexcept {
        if (this != &o) { if (h_) s7p_close(h_); h_ = o.h_; o.h_ = 0; }
        return *this;
    }

    /// Pinned certificate; password / user only when the CPU protection needs them.
    void connect(const std::string& cert_sha256, const char* password = nullptr, const char* user = nullptr) {
        detail::take(s7p_connect(h_, cert_sha256.c_str(), password, user));
    }

    std::string cpu_state() { return detail::take(s7p_cpu_state(h_)); }
    std::string cycle_times() { return detail::take(s7p_cycle_times(h_)); }
    std::string blocks(int max_number = 9999, int max_ob_number = 999) {
        return detail::take(s7p_blocks(h_, max_number, max_ob_number));
    }
    std::string browse() { return detail::take(s7p_browse(h_)); }
    std::string read(const std::vector<std::string>& names) {
        return detail::take(s7p_read(h_, detail::json_array(names).c_str()));
    }
    std::string read(std::initializer_list<std::string> names) { return read(std::vector<std::string>(names)); }
    /// Writing is refused until it is switched on here.
    void allow_write(bool on = true) { detail::take(s7p_allow_write(h_, on ? 1 : 0)); }
    /// items: JSON array [{"name":"MyDb.Setpoint","value":12.5}, ...]; result per item, see s7p_write.
    std::string write(const std::string& items_json) { return detail::take(s7p_write(h_, items_json.c_str())); }
    bool has_changed(const std::vector<std::string>& names) {
        return detail::take(s7p_has_changed(h_, detail::json_array(names).c_str())) == "true";
    }
    void refresh() { detail::take(s7p_refresh(h_)); }
    std::string read_attributes(uint32_t rid, const std::vector<uint32_t>& ids) {
        std::string s = "[";
        for (size_t i = 0; i < ids.size(); ++i) s += (i ? "," : "") + std::to_string(ids[i]);
        return detail::take(s7p_read_attributes(h_, rid, (s + "]").c_str()));
    }
    std::string alarms(int language_id = 1033) { return detail::take(s7p_alarms(h_, language_id)); }
    std::string comments(uint32_t rid) { return detail::take(s7p_comments(h_, rid)); }

private:
    s7p_handle h_;
};

}  // namespace s7p

#endif  // S7PLUS_OPEN_HPP
