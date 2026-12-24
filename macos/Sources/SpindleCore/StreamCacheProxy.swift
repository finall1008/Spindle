import Darwin
import Foundation

/// 本地单流边听边存 HTTP 代理（仅监听 127.0.0.1 随机可用端口）。
/// libmpv 拉取原始直连流时，代理单次向 Emby 发起上游请求，一边转发给 libmpv（支持 Range / 206），
/// 一边将从 byte 0 开始的完整流写入 `stream-cache` 临时 `.part` 文件；
/// 下载完整后原子移动到 `stream-cache/<trackId>.<ext>` 并按上限执行 LRU 裁剪。
public final class StreamCacheProxy: @unchecked Sendable {
    public struct RegisteredStream: Sendable {
        public let token: String
        public let trackId: String
        public let fileExtension: String
        public let upstreamURL: URL
        public let cacheDir: URL
        public let maxCacheBytes: Int64
    }

    private struct StreamRecord {
        let info: RegisteredStream
        let onCached: @Sendable () -> Void
    }

    private let stateLock = NSLock()
    private var records: [String: StreamRecord] = [:]
    private var tokenOrder: [String] = []
    private var listenFD: Int32 = -1
    private var stopped = false

    public private(set) var port: UInt16 = 0
    private let acceptQueue = DispatchQueue(label: "top.finall.spindle.stream-proxy.accept", qos: .utility)

    public init() {
        startListener()
    }

    deinit {
        stop()
    }

    public var isRunning: Bool {
        stateLock.withLock { listenFD >= 0 && !stopped && port > 0 }
    }

    public func stop() {
        let fdToClose: Int32 = stateLock.withLock {
            stopped = true
            let fd = listenFD
            listenFD = -1
            return fd
        }
        if fdToClose >= 0 {
            Darwin.shutdown(fdToClose, SHUT_RDWR)
            Darwin.close(fdToClose)
        }
    }

    /// 为一首原始直连曲目分配本地代理 URL。
    public func proxyURL(
        trackId: String,
        fileExtension: String,
        upstreamURL: URL,
        cacheDir: URL,
        maxCacheBytes: Int64,
        onCached: @escaping @Sendable () -> Void = {}
    ) -> URL? {
        let currentPort: UInt16 = stateLock.withLock {
            guard !stopped, listenFD >= 0 else { return 0 }
            return port
        }
        guard currentPort > 0 else { return nil }

        let sanitizedExt = Self.sanitizeExtension(fileExtension)
        let token = UUID().uuidString.lowercased()
        let info = RegisteredStream(
            token: token,
            trackId: trackId,
            fileExtension: sanitizedExt,
            upstreamURL: upstreamURL,
            cacheDir: cacheDir,
            maxCacheBytes: maxCacheBytes
        )

        stateLock.withLock {
            records[token] = StreamRecord(info: info, onCached: onCached)
            tokenOrder.append(token)
            // 保留最近 64 个注册项，足以覆盖当前播放、预加载下一首与重试/seek
            while tokenOrder.count > 64 {
                let oldest = tokenOrder.removeFirst()
                records.removeValue(forKey: oldest)
            }
        }

        return URL(string: "http://127.0.0.1:\(currentPort)/stream/\(token)")
    }

    public static func fileExtension(for track: Track) -> String {
        let ext = track.container.lowercased().trimmingCharacters(in: CharacterSet.alphanumerics.inverted)
        if !ext.isEmpty { return ext }
        let codec = track.codec.lowercased().trimmingCharacters(in: CharacterSet.alphanumerics.inverted)
        return codec.isEmpty ? "audio" : codec
    }

    private static func sanitizeExtension(_ ext: String) -> String {
        let clean = ext.lowercased().trimmingCharacters(in: CharacterSet.alphanumerics.inverted)
        return clean.isEmpty ? "audio" : clean
    }

    private func startListener() {
        let fd = Darwin.socket(AF_INET, SOCK_STREAM, 0)
        guard fd >= 0 else { return }

        var yes: Int32 = 1
        setsockopt(fd, SOL_SOCKET, SO_REUSEADDR, &yes, socklen_t(MemoryLayout<Int32>.size))
        setsockopt(fd, SOL_SOCKET, SO_NOSIGPIPE, &yes, socklen_t(MemoryLayout<Int32>.size))

        var addr = sockaddr_in()
        addr.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
        addr.sin_family = sa_family_t(AF_INET)
        addr.sin_port = 0
        addr.sin_addr = in_addr(s_addr: inet_addr("127.0.0.1"))

        let bindRes = withUnsafePointer(to: &addr) { ptr in
            ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                Darwin.bind(fd, sa, socklen_t(MemoryLayout<sockaddr_in>.size))
            }
        }
        guard bindRes == 0 else {
            Darwin.close(fd)
            return
        }

        guard Darwin.listen(fd, 32) == 0 else {
            Darwin.close(fd)
            return
        }

        var boundAddr = sockaddr_in()
        var addrLen = socklen_t(MemoryLayout<sockaddr_in>.size)
        let nameRes = withUnsafeMutablePointer(to: &boundAddr) { ptr in
            ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                Darwin.getsockname(fd, sa, &addrLen)
            }
        }
        guard nameRes == 0 else {
            Darwin.close(fd)
            return
        }

        let assignedPort = UInt16(bigEndian: boundAddr.sin_port)
        stateLock.withLock {
            listenFD = fd
            port = assignedPort
        }

        acceptQueue.async { [weak self] in
            self?.acceptLoop(listenFD: fd)
        }
    }

    private func acceptLoop(listenFD: Int32) {
        while true {
            var clientAddr = sockaddr_in()
            var clientLen = socklen_t(MemoryLayout<sockaddr_in>.size)
            let clientFD = withUnsafeMutablePointer(to: &clientAddr) { ptr in
                ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                    Darwin.accept(listenFD, sa, &clientLen)
                }
            }
            if clientFD < 0 {
                if errno == EINTR { continue }
                break
            }
            var yes: Int32 = 1
            setsockopt(clientFD, SOL_SOCKET, SO_NOSIGPIPE, &yes, socklen_t(MemoryLayout<Int32>.size))

            DispatchQueue.global(qos: .userInitiated).async { [weak self] in
                guard let self else {
                    Darwin.close(clientFD)
                    return
                }
                self.handleClient(fd: clientFD)
            }
        }
    }

    private func lookupRecord(token: String) -> StreamRecord? {
        stateLock.withLock { records[token] }
    }

    private func handleClient(fd: Int32) {
        guard let req = Self.readHTTPRequest(fd: fd) else {
            Darwin.close(fd)
            return
        }
        guard req.method == "GET" || req.method == "HEAD" else {
            Self.sendSimpleResponse(fd: fd, status: 405, reason: "Method Not Allowed")
            Darwin.close(fd)
            return
        }

        let pathOnly = req.target.split(separator: "?", maxSplits: 1).first.map(String.init) ?? req.target
        guard pathOnly.hasPrefix("/stream/") else {
            Self.sendSimpleResponse(fd: fd, status: 404, reason: "Not Found")
            Darwin.close(fd)
            return
        }
        let token = String(pathOnly.dropFirst("/stream/".count))
        guard let record = lookupRecord(token: token) else {
            Self.sendSimpleResponse(fd: fd, status: 404, reason: "Not Found")
            Darwin.close(fd)
            return
        }

        // 若目标缓存文件已落盘，直接从本地文件响应（支持 Range），避免重复拉流
        let destURL = record.info.cacheDir.appendingPathComponent("\(record.info.trackId).\(record.info.fileExtension)")
        if FileManager.default.fileExists(atPath: destURL.path) {
            try? FileManager.default.setAttributes([.modificationDate: Date()], ofItemAtPath: destURL.path)
            Self.serveLocalFile(fd: fd, fileURL: destURL, method: req.method, rangeHeader: req.headers["range"])
            Darwin.close(fd)
            return
        }

        // 上游流式代理 + 单流边听边存
        let relay = UpstreamStreamRelay(
            clientFD: fd,
            method: req.method,
            rangeHeader: req.headers["range"],
            record: record
        )
        relay.start()
    }

    // MARK: - HTTP Request Parsing & Local File Serving

    private struct HTTPRequest {
        let method: String
        let target: String
        let headers: [String: String]
    }

    private static func readHTTPRequest(fd: Int32) -> HTTPRequest? {
        var tv = timeval(tv_sec: 15, tv_usec: 0)
        setsockopt(fd, SOL_SOCKET, SO_RCVTIMEO, &tv, socklen_t(MemoryLayout<timeval>.size))

        var buffer = Data()
        var chunk = [UInt8](repeating: 0, count: 4096)
        let delimiter = Data([13, 10, 13, 10]) // \r\n\r\n

        while buffer.count < 65_536 {
            let n = Darwin.recv(fd, &chunk, chunk.count, 0)
            if n <= 0 { break }
            buffer.append(chunk, count: n)
            if buffer.range(of: delimiter) != nil { break }
        }

        guard let headerEnd = buffer.range(of: delimiter),
              let headerText = String(data: buffer.subdata(in: 0..<headerEnd.lowerBound), encoding: .utf8) else {
            return nil
        }
        let lines = headerText.components(separatedBy: "\r\n")
        guard let requestLine = lines.first else { return nil }
        let parts = requestLine.split(separator: " ")
        guard parts.count >= 2 else { return nil }

        var headers: [String: String] = [:]
        for line in lines.dropFirst() {
            guard let colon = line.firstIndex(of: ":") else { continue }
            let key = line[..<colon].trimmingCharacters(in: .whitespaces).lowercased()
            let val = line[line.index(after: colon)...].trimmingCharacters(in: .whitespaces)
            headers[key] = val
        }
        return HTTPRequest(method: String(parts[0]).uppercased(), target: String(parts[1]), headers: headers)
    }

    private static func serveLocalFile(fd: Int32, fileURL: URL, method: String, rangeHeader: String?) {
        guard let attrs = try? FileManager.default.attributesOfItem(atPath: fileURL.path),
              let totalSize = (attrs[.size] as? NSNumber)?.int64Value,
              let fh = try? FileHandle(forReadingFrom: fileURL) else {
            sendSimpleResponse(fd: fd, status: 404, reason: "Not Found")
            return
        }
        defer { try? fh.close() }

        var start: Int64 = 0
        var end: Int64 = max(0, totalSize - 1)
        var isPartial = false

        if let rangeHeader, let parsed = parseByteRange(rangeHeader, totalLength: totalSize) {
            start = parsed.start
            end = parsed.end
            isPartial = true
        } else if rangeHeader != nil && totalSize > 0 {
            let header = "HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */\(totalSize)\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
            _ = sendAll(fd: fd, data: Data(header.utf8))
            return
        }

        let length = totalSize == 0 ? 0 : (end - start + 1)
        var headerLines = [
            isPartial ? "HTTP/1.1 206 Partial Content" : "HTTP/1.1 200 OK",
            "Accept-Ranges: bytes",
            "Content-Type: application/octet-stream",
            "Content-Length: \(length)",
            "Connection: close",
        ]
        if isPartial {
            headerLines.append("Content-Range: bytes \(start)-\(end)/\(totalSize)")
        }
        let headerData = Data((headerLines.joined(separator: "\r\n") + "\r\n\r\n").utf8)
        guard sendAll(fd: fd, data: headerData) else { return }
        if method == "HEAD" || length == 0 { return }

        do {
            try fh.seek(toOffset: UInt64(start))
            var remaining = length
            while remaining > 0 {
                let toRead = Int(min(remaining, 65_536))
                guard let chunk = try fh.read(upToCount: toRead), !chunk.isEmpty else { break }
                guard sendAll(fd: fd, data: chunk) else { break }
                remaining -= Int64(chunk.count)
            }
        } catch {
            // 客户端断开或读失败
        }
    }

    static func parseByteRange(_ header: String, totalLength: Int64) -> (start: Int64, end: Int64)? {
        guard totalLength > 0 else { return nil }
        let trimmed = header.trimmingCharacters(in: .whitespacesAndNewlines)
        guard trimmed.lowercased().hasPrefix("bytes=") else { return nil }
        let spec = String(trimmed.dropFirst("bytes=".count)).split(separator: ",").first.map(String.init) ?? ""
        let parts = spec.split(separator: "-", omittingEmptySubsequences: false)
        guard parts.count == 2 else { return nil }

        let startStr = parts[0].trimmingCharacters(in: .whitespaces)
        let endStr = parts[1].trimmingCharacters(in: .whitespaces)

        if startStr.isEmpty {
            // suffix range: bytes=-500
            guard let suffix = Int64(endStr), suffix > 0 else { return nil }
            let start = max(0, totalLength - suffix)
            return (start, totalLength - 1)
        }
        guard let start = Int64(startStr), start >= 0, start < totalLength else { return nil }
        if endStr.isEmpty {
            return (start, totalLength - 1)
        }
        guard let rawEnd = Int64(endStr), rawEnd >= start else { return nil }
        return (start, min(rawEnd, totalLength - 1))
    }

    static func parseContentRange(_ header: String) -> (start: Int64, end: Int64, total: Int64)? {
        // 格式: "bytes 0-12345/12346"
        let trimmed = header.trimmingCharacters(in: .whitespacesAndNewlines)
        guard trimmed.lowercased().hasPrefix("bytes ") else { return nil }
        let rest = String(trimmed.dropFirst("bytes ".count))
        let slashParts = rest.split(separator: "/")
        guard slashParts.count == 2, let total = Int64(slashParts[1]), total > 0 else { return nil }
        let rangeParts = slashParts[0].split(separator: "-")
        guard rangeParts.count == 2,
              let start = Int64(rangeParts[0]),
              let end = Int64(rangeParts[1]),
              start >= 0, end >= start else { return nil }
        return (start, end, total)
    }

    fileprivate static func sendSimpleResponse(fd: Int32, status: Int, reason: String) {
        let text = "HTTP/1.1 \(status) \(reason)\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
        _ = sendAll(fd: fd, data: Data(text.utf8))
    }

    fileprivate static func sendAll(fd: Int32, data: Data) -> Bool {
        data.withUnsafeBytes { rawBuf in
            guard let base = rawBuf.baseAddress else { return true }
            var sent = 0
            let total = rawBuf.count
            while sent < total {
                let n = Darwin.send(fd, base.advanced(by: sent), total - sent, 0)
                if n > 0 {
                    sent += n
                } else if n < 0 && errno == EINTR {
                    continue
                } else {
                    return false
                }
            }
            return true
        }
    }

    /// 按最后修改时间（LRU）裁剪流缓存目录至 maxBytes 以下。
    public static func trimCache(in dir: URL, maxBytes: Int64) {
        guard maxBytes >= 0 else { return }
        let fm = FileManager.default
        guard let files = try? fm.contentsOfDirectory(
            at: dir,
            includingPropertiesForKeys: [.fileSizeKey, .contentModificationDateKey]
        ) else { return }

        struct Entry {
            let url: URL
            let size: Int64
            let date: Date
        }

        var entries: [Entry] = []
        var total: Int64 = 0
        for f in files where !f.lastPathComponent.hasSuffix(".part") && !f.lastPathComponent.contains(".part.") {
            let vals = try? f.resourceValues(forKeys: [.fileSizeKey, .contentModificationDateKey])
            let sz = Int64(vals?.fileSize ?? 0)
            let dt = vals?.contentModificationDate ?? .distantPast
            entries.append(Entry(url: f, size: sz, date: dt))
            total += sz
        }
        guard total > maxBytes else { return }
        entries.sort { $0.date < $1.date }
        for e in entries {
            if total <= maxBytes { break }
            try? fm.removeItem(at: e.url)
            total -= e.size
        }
    }

    // MARK: - Single-Stream Upstream Relay + Cache Writer

    private final class UpstreamStreamRelay: NSObject, URLSessionDataDelegate, @unchecked Sendable {
        private let clientFD: Int32
        private let method: String
        private let rangeHeader: String?
        private let record: StreamRecord
        private let writeQueue = DispatchQueue(label: "top.finall.spindle.stream-proxy.relay", qos: .userInitiated)
        private let lock = NSLock()

        private var session: URLSession?
        private var task: URLSessionDataTask?
        private var pendingChunks = 0
        private var suspended = false
        private var aborted = false
        private var headersSent = false

        // 单流写入缓存状态（仅当响应包含从 0 到末尾的完整文件时启用）
        private var cachingEnabled = false
        private var expectedTotalBytes: Int64?
        private var bytesWrittenToPart: Int64 = 0
        private var partURL: URL?
        private var partHandle: FileHandle?

        init(clientFD: Int32, method: String, rangeHeader: String?, record: StreamRecord) {
            self.clientFD = clientFD
            self.method = method
            self.rangeHeader = rangeHeader
            self.record = record
            super.init()
        }

        func start() {
            let cfg = URLSessionConfiguration.ephemeral
            cfg.requestCachePolicy = .reloadIgnoringLocalCacheData
            cfg.timeoutIntervalForRequest = 30
            cfg.timeoutIntervalForResource = 3600
            let delegateQueue = OperationQueue()
            delegateQueue.maxConcurrentOperationCount = 1
            let session = URLSession(configuration: cfg, delegate: self, delegateQueue: delegateQueue)
            self.session = session

            var req = URLRequest(url: record.info.upstreamURL)
            req.httpMethod = method
            if let rangeHeader {
                req.setValue(rangeHeader, forHTTPHeaderField: "Range")
            }

            let dataTask = session.dataTask(with: req)
            self.task = dataTask
            dataTask.resume()
        }

        func urlSession(
            _ session: URLSession,
            dataTask: URLSessionDataTask,
            didReceive response: URLResponse,
            completionHandler: @escaping (URLSession.ResponseDisposition) -> Void
        ) {
            guard let http = response as? HTTPURLResponse else {
                writeQueue.async { [self] in
                    StreamCacheProxy.sendSimpleResponse(fd: self.clientFD, status: 502, reason: "Bad Gateway")
                    self.cleanupAndClose(commitCache: false)
                }
                completionHandler(.cancel)
                return
            }

            let status = http.statusCode
            let reason = HTTPURLResponse.localizedString(forStatusCode: status)
            let contentType = http.value(forHTTPHeaderField: "Content-Type") ?? "application/octet-stream"
            let contentLengthHeader = http.value(forHTTPHeaderField: "Content-Length")
            let contentRangeHeader = http.value(forHTTPHeaderField: "Content-Range")
            let acceptRanges = http.value(forHTTPHeaderField: "Accept-Ranges") ?? "bytes"

            var headerLines = [
                "HTTP/1.1 \(status) \(reason)",
                "Content-Type: \(contentType)",
                "Accept-Ranges: \(acceptRanges)",
                "Connection: close",
            ]
            if let contentLengthHeader {
                headerLines.append("Content-Length: \(contentLengthHeader)")
            }
            if let contentRangeHeader {
                headerLines.append("Content-Range: \(contentRangeHeader)")
            }

            let headerData = Data((headerLines.joined(separator: "\r\n") + "\r\n\r\n").utf8)

            // 判断本次上游响应是否覆盖完整文件（200 OK 或 206 bytes 0-(total-1)/total）
            var shouldCache = false
            var expectedBytes: Int64?
            if method == "GET" && record.info.maxCacheBytes > 0 {
                if status == 200 {
                    shouldCache = true
                    if let cl = contentLengthHeader.flatMap(Int64.init), cl > 0 {
                        expectedBytes = cl
                    }
                } else if status == 206, let cr = contentRangeHeader,
                          let parsed = StreamCacheProxy.parseContentRange(cr),
                          parsed.start == 0, parsed.end + 1 == parsed.total {
                    shouldCache = true
                    expectedBytes = parsed.total
                }
            }

            let cachePlan = shouldCache
            let expectedLength = expectedBytes
            writeQueue.async { [self] in
                if cachePlan {
                    self.preparePartFile(expectedBytes: expectedLength)
                }
                if !StreamCacheProxy.sendAll(fd: self.clientFD, data: headerData) {
                    self.abortFromWriteQueue()
                } else {
                    self.headersSent = true
                }
            }

            completionHandler(.allow)
        }

        func urlSession(_ session: URLSession, dataTask: URLSessionDataTask, didReceive data: Data) {
            if lock.withLock({ aborted }) {
                dataTask.cancel()
                return
            }

            let shouldSuspend = lock.withLock { () -> Bool in
                pendingChunks += 1
                if pendingChunks >= 16 && !suspended {
                    suspended = true
                    return true
                }
                return false
            }
            if shouldSuspend {
                dataTask.suspend()
            }

            writeQueue.async { [self] in
                defer {
                    let shouldResume = self.lock.withLock { () -> Bool in
                        self.pendingChunks = max(0, self.pendingChunks - 1)
                        if self.suspended && self.pendingChunks <= 8 && !self.aborted {
                            self.suspended = false
                            return true
                        }
                        return false
                    }
                    if shouldResume {
                        self.task?.resume()
                    }
                }

                guard !self.lock.withLock({ self.aborted }) else { return }

                if !StreamCacheProxy.sendAll(fd: self.clientFD, data: data) {
                    self.abortFromWriteQueue()
                    return
                }

                if self.cachingEnabled, let fh = self.partHandle {
                    do {
                        try fh.write(contentsOf: data)
                        self.bytesWrittenToPart += Int64(data.count)
                    } catch {
                        // 写缓存失败不影响正常流式播放
                        self.discardPartFile()
                    }
                }
            }
        }

        func urlSession(_ session: URLSession, task: URLSessionTask, didCompleteWithError error: Error?) {
            let completedCleanly = (error == nil)
            writeQueue.async { [self] in
                if !completedCleanly && !self.headersSent && !self.lock.withLock({ self.aborted }) {
                    StreamCacheProxy.sendSimpleResponse(fd: self.clientFD, status: 502, reason: "Bad Gateway")
                }
                let canCommit = completedCleanly && !self.lock.withLock({ self.aborted })
                self.cleanupAndClose(commitCache: canCommit)
            }
        }

        private func preparePartFile(expectedBytes: Int64?) {
            let cacheDir = record.info.cacheDir
            do {
                try FileManager.default.createDirectory(at: cacheDir, withIntermediateDirectories: true)
                let tmpName = "\(record.info.trackId).\(record.info.fileExtension).part.\(UUID().uuidString.prefix(8))"
                let tmpURL = cacheDir.appendingPathComponent(tmpName)
                FileManager.default.createFile(atPath: tmpURL.path, contents: nil)
                let fh = try FileHandle(forWritingTo: tmpURL)
                self.partURL = tmpURL
                self.partHandle = fh
                self.expectedTotalBytes = expectedBytes
                self.bytesWrittenToPart = 0
                self.cachingEnabled = true
            } catch {
                self.cachingEnabled = false
            }
        }

        private func discardPartFile() {
            cachingEnabled = false
            if let fh = partHandle {
                try? fh.close()
                partHandle = nil
            }
            if let url = partURL {
                try? FileManager.default.removeItem(at: url)
                partURL = nil
            }
        }

        private func abortFromWriteQueue() {
            let alreadyAborted = lock.withLock { () -> Bool in
                if aborted { return true }
                aborted = true
                return false
            }
            guard !alreadyAborted else { return }
            discardPartFile()
            task?.cancel()
        }

        private func cleanupAndClose(commitCache: Bool) {
            if commitCache, cachingEnabled, let fh = partHandle, let tmpURL = partURL {
                let complete: Bool
                if let expected = expectedTotalBytes {
                    complete = (bytesWrittenToPart == expected && expected > 0)
                } else {
                    complete = bytesWrittenToPart > 0
                }
                try? fh.synchronize()
                try? fh.close()
                partHandle = nil
                partURL = nil
                cachingEnabled = false

                if complete {
                    let destURL = record.info.cacheDir.appendingPathComponent("\(record.info.trackId).\(record.info.fileExtension)")
                    let fm = FileManager.default
                    try? fm.removeItem(at: destURL)
                    if (try? fm.moveItem(at: tmpURL, to: destURL)) != nil {
                        StreamCacheProxy.trimCache(in: record.info.cacheDir, maxBytes: record.info.maxCacheBytes)
                        record.onCached()
                    } else {
                        try? fm.removeItem(at: tmpURL)
                    }
                } else {
                    try? FileManager.default.removeItem(at: tmpURL)
                }
            } else {
                discardPartFile()
            }

            Darwin.shutdown(clientFD, SHUT_RDWR)
            Darwin.close(clientFD)
            session?.finishTasksAndInvalidate()
            session = nil
            task = nil
        }
    }
}
