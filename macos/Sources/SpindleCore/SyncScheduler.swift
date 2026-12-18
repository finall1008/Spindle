import Foundation

/// Emby WebSocket 实时同步 + 定时周期同步
@MainActor
public final class SyncScheduler {
    private let client: EmbyClient
    private let library: LibraryRepository
    private let settings: SettingsStore

    private var wsTask: URLSessionWebSocketTask?
    private var receiveTask: Task<Void, Never>?
    private var keepAliveTask: Task<Void, Never>?
    private var reconnectTask: Task<Void, Never>?
    private var periodicTask: Task<Void, Never>?
    private var active = false

    public init(client: EmbyClient, library: LibraryRepository, settings: SettingsStore) {
        self.client = client
        self.library = library
        self.settings = settings
    }

    public func start() {
        active = true
        guard client.session != nil else { return }
        library.requestSync(delayMs: 300)
        connectWebSocket()
        schedulePeriodic()
    }

    public func stop() {
        active = false
        disconnectWebSocket()
        periodicTask?.cancel()
        periodicTask = nil
    }

    public func schedulePeriodic() {
        periodicTask?.cancel()
        periodicTask = nil
        let sec = settings.syncInterval.seconds
        guard active, sec > 0, client.session != nil else { return }
        periodicTask = Task { [weak self] in
            while !Task.isCancelled {
                try? await Task.sleep(nanoseconds: UInt64(sec) * 1_000_000_000)
                guard !Task.isCancelled, let self, self.active else { break }
                _ = await self.library.sync()
            }
        }
    }

    private func disconnectWebSocket() {
        reconnectTask?.cancel()
        keepAliveTask?.cancel()
        receiveTask?.cancel()
        wsTask?.cancel(with: .normalClosure, reason: nil)
        wsTask = nil
    }

    private func connectWebSocket() {
        guard active, wsTask == nil, let url = client.webSocketURL() else { return }
        let task = URLSession.shared.webSocketTask(with: url)
        wsTask = task
        task.resume()

        Task {
            try? await task.send(.string(#"{"MessageType":"SessionsStart","Data":"0,1500"}"#))
        }

        keepAliveTask?.cancel()
        keepAliveTask = Task { [weak self] in
            while !Task.isCancelled {
                try? await Task.sleep(nanoseconds: 30_000_000_000)
                guard !Task.isCancelled, let ws = self?.wsTask else { break }
                try? await ws.send(.string(#"{"MessageType":"KeepAlive"}"#))
            }
        }

        receiveTask?.cancel()
        receiveTask = Task { [weak self] in
            while !Task.isCancelled {
                guard let self, let ws = self.wsTask else { break }
                do {
                    let message = try await ws.receive()
                    if case .string(let text) = message,
                       let data = text.data(using: .utf8),
                       let obj = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
                       let type = obj["MessageType"] as? String {
                        if type == "LibraryChanged" || type == "UserDataChanged" {
                            self.library.requestSync(delayMs: 2500)
                        }
                    }
                } catch {
                    self.scheduleReconnect()
                    break
                }
            }
        }
    }

    private func scheduleReconnect() {
        wsTask?.cancel(with: .goingAway, reason: nil)
        wsTask = nil
        keepAliveTask?.cancel()
        guard active else { return }
        reconnectTask?.cancel()
        reconnectTask = Task { [weak self] in
            try? await Task.sleep(nanoseconds: 10_000_000_000)
            guard !Task.isCancelled else { return }
            self?.connectWebSocket()
        }
    }
}
