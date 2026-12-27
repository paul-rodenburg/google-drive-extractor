import Foundation
import zlib

struct DriveError: LocalizedError {
    let message: String
    init(_ message: String) { self.message = message }
    var errorDescription: String? { message }
}

struct ZIPMember: Equatable {
    var index = 0
    let name: Data
    let parts: [String]
    let directory: Bool
    let size: UInt64
    let compressedSize: UInt64
    let offset: UInt64
    let crc: UInt32
    let method: UInt16
    let flags: UInt16
    let date: Date?

    var path: String { parts.joined(separator: "/") }
}

struct ZIPArchive: Equatable {
    let url: URL
    let size: UInt64
    let modified: Date
    let members: [ZIPMember]
    var name: String { url.lastPathComponent }
    var fileCount: Int { members.lazy.filter { !$0.directory }.count }

    static func read(_ url: URL, check: () throws -> Void) throws -> ZIPArchive {
        let zip = try ZIPReader(url)
        return try zip.catalog(check: check)
    }
}

final class ZIPReader {
    private let url: URL
    private let file: FileHandle
    private let length: UInt64
    private let modified: Date
    private static let legacyCharacters = Array(
        "ÇüéâäàåçêëèïîìÄÅÉæÆôöòûùÿÖÜ¢£¥₧ƒáíóúñÑªº¿⌐¬½¼¡«»░▒▓│┤╡╢╖╕╣║╗╝╜╛┐" +
        "└┴┬├─┼╞╟╚╔╩╦╠═╬╧╨╤╥╙╘╒╓╫╪┘┌█▄▌▐▀αßΓπΣσµτΦΘΩδ∞φε∩≡±≥≤⌠⌡÷≈°∙·√ⁿ²■ "
    )

    init(_ url: URL) throws {
        self.url = url
        let attributes = try FileManager.default.attributesOfItem(atPath: url.path)
        guard attributes[.type] as? FileAttributeType == .typeRegular,
              let size = attributes[.size] as? NSNumber, let date = attributes[.modificationDate] as? Date else {
            throw DriveError("Choose a regular ZIP file.")
        }
        length = size.uint64Value
        modified = date
        file = try FileHandle(forReadingFrom: url)
    }

    private func data(_ offset: UInt64, _ count: Int) throws -> Data {
        guard offset <= length, UInt64(count) <= length - offset else { throw invalid }
        try file.seek(toOffset: offset)
        guard count > 0 else { return Data() }
        var result = Data()
        while result.count < count {
            guard let chunk = try file.read(upToCount: count - result.count), !chunk.isEmpty else { throw invalid }
            result.append(chunk)
        }
        return result
    }

    private var invalid: DriveError { DriveError("Invalid or truncated ZIP.") }

    func catalog(check: () throws -> Void) throws -> ZIPArchive {
        let tailOffset = length - min(length, 65_557)
        let tail = try data(tailOffset, Int(length - tailOffset))
        guard tail.count >= 22,
              let end = stride(from: tail.count - 22, through: 0, by: -1).first(where: {
                  tail.u32($0) == 0x06054b50 && $0 + 22 + Int(tail.u16($0 + 20)) == tail.count
              }) else { throw invalid }
        guard tail.u16(end + 4) == 0, tail.u16(end + 6) == 0, tail.u16(end + 8) == tail.u16(end + 10) else {
            throw DriveError("Multi-volume ZIPs are unsupported. Add independent ZIP files.")
        }

        var count = UInt64(tail.u16(end + 10))
        var bytes = UInt64(tail.u32(end + 12))
        var offset = UInt64(tail.u32(end + 16))
        var limit = tailOffset + UInt64(end)
        if limit >= 20 {
            let locator = try data(limit - 20, 20)
            if locator.u32(0) == 0x07064b50 {
                guard locator.u32(4) == 0, locator.u32(16) == 1,
                      locator.u64(8) <= limit - 20, limit - 20 - locator.u64(8) >= 56 else { throw invalid }
                limit = locator.u64(8)
                let record = try data(limit, 56)
                guard record.u32(0) == 0x06064b50, record.u32(16) == 0, record.u32(20) == 0,
                      record.u64(24) == record.u64(32) else { throw invalid }
                count = record.u64(32)
                bytes = record.u64(40)
                offset = record.u64(48)
            }
        }

        guard offset <= limit, bytes <= limit - offset, count <= bytes / 46 else { throw invalid }
        guard count > 0 else { throw DriveError("This ZIP is empty.") }
        let centralEnd = offset + bytes
        var members: [ZIPMember] = []
        for _ in 0..<count {
            try check()
            guard centralEnd - offset >= 46 else { throw invalid }
            let header = try data(offset, 46)
            guard header.u32(0) == 0x02014b50 else { throw invalid }
            let nameLength = Int(header.u16(28))
            let extraLength = Int(header.u16(30))
            let entryLength = UInt64(46 + nameLength + extraLength + Int(header.u16(32)))
            guard entryLength <= centralEnd - offset else { throw invalid }
            let name = try data(offset + 46, nameLength)
            let extra = try data(offset + 46 + UInt64(nameLength), extraLength)
            offset += entryLength
            var entry = try member(header, name: name, extra: extra)
            entry.index = members.count
            members.append(entry)
        }
        return ZIPArchive(url: url, size: length, modified: modified, members: members)
    }

    private func member(_ header: Data, name: Data, extra: Data) throws -> ZIPMember {
        let flags = header.u16(8)
        let method = header.u16(10)
        let attributes = header.u32(38)
        let kind = (attributes >> 16) & 0xF000
        let decoded: String
        if let utf8 = String(data: name, encoding: .utf8) { decoded = utf8 }
        else if flags & 0x800 == 0 {
            decoded = String(name.map { $0 < 128 ? Character(UnicodeScalar($0)) : Self.legacyCharacters[Int($0) - 128] })
        } else { throw invalid }

        guard decoded.firstMatch(of: /^[a-zA-Z]:/) == nil else { throw DriveError("Unsupported drive path.") }
        let path = decoded.replacingOccurrences(of: "\\", with: "/")
        let directory = path.hasSuffix("/") || attributes & 16 != 0 || kind == 0x4000
        let parts = path.utf8.split(separator: 47, omittingEmptySubsequences: false).map { String(decoding: $0, as: UTF8.self) }
        var components = parts
        while components.last == "" { components.removeLast() }
        guard !components.isEmpty, components.count <= 256, !components.contains(where: {
            $0.isEmpty || $0 == "." || $0 == ".." || $0.contains("\0")
        }) else { throw DriveError("Unsupported path “\(path)”.") }

        components = components.map { safeName($0) }
        guard flags & 0x2041 == 0, (kind == 0 || kind == 0x8000 || kind == 0x4000),
              attributes & 0x400 == 0 else {
            throw DriveError("Encrypted entries, links, and special files are unsupported (“\(path)”).")
        }
        guard method == 0 || method == 8 else { throw DriveError("Unsupported compression for “\(path)”.") }

        var size = UInt64(header.u32(24))
        var compressedSize = UInt64(header.u32(20))
        var offset = UInt64(header.u32(42))
        var disk = UInt32(header.u16(34))
        var date = Self.dosDate(day: header.u16(14), time: header.u16(12))
        var index = 0
        while index < extra.count {
            guard extra.count - index >= 4 else { throw invalid }
            let field = extra.u16(index)
            let fieldLength = Int(extra.u16(index + 2))
            index += 4
            guard fieldLength <= extra.count - index else { throw invalid }
            let end = index + fieldLength
            if field == 1 {
                func wide(_ value: UInt64) throws -> UInt64 {
                    guard value == UInt32.max else { return value }
                    guard end - index >= 8 else { throw invalid }
                    defer { index += 8 }
                    return extra.u64(index)
                }
                size = try wide(size)
                compressedSize = try wide(compressedSize)
                offset = try wide(offset)
                if disk == UInt16.max {
                    guard end - index >= 4 else { throw invalid }
                    disk = extra.u32(index)
                }
            } else if field == 0x5455, fieldLength >= 5, extra[index] & 1 != 0 {
                date = Date(timeIntervalSince1970: TimeInterval(Int32(bitPattern: extra.u32(index + 1))))
            }
            index = end
        }
        guard disk == 0, offset < length, compressedSize <= length, !directory || size == 0 else { throw invalid }
        return ZIPMember(name: name, parts: components, directory: directory, size: size,
                         compressedSize: compressedSize, offset: offset, crc: header.u32(16),
                         method: method, flags: flags, date: date)
    }

    private static func dosDate(day: UInt16, time: UInt16) -> Date? {
        let month = Int(day >> 5 & 15)
        let date = Int(day & 31)
        guard (1...12).contains(month), (1...31).contains(date) else { return nil }
        return Calendar(identifier: .gregorian).date(from: DateComponents(
            year: Int(day >> 9) + 1980, month: month, day: date, hour: Int(time >> 11),
            minute: Int(time >> 5 & 63), second: Int(time & 31) * 2))
    }

    func extract(_ member: ZIPMember, to output: FileHandle, check: () throws -> Void,
                 progress: (UInt64) -> Void) throws {
        try stream(member, check: check) { bytes in
            try output.write(contentsOf: Data(bytes))
            progress(UInt64(bytes.count))
        }
    }

    func stream(_ member: ZIPMember, check: () throws -> Void, consume: (UnsafeRawBufferPointer) throws -> Void) throws {
        let local = try data(member.offset, 30)
        let nameOffset = member.offset + 30
        let start = nameOffset + UInt64(local.u16(26)) + UInt64(local.u16(28))
        guard local.u32(0) == 0x04034b50, local.u16(6) == member.flags, local.u16(8) == member.method,
              try data(nameOffset, Int(local.u16(26))) == member.name,
              start <= length, member.compressedSize <= length - start else { throw invalid }
        var crc: UInt = 0
        var written: UInt64 = 0
        let damaged = DriveError("Damaged file in \(url.lastPathComponent) — \(member.path).")
        func write(_ bytes: UnsafeRawBufferPointer) throws {
            try check()
            let count = UInt64(bytes.count)
            guard count <= member.size - written else { throw damaged }
            if bytes.isEmpty { return }
            crc = crc32(crc, bytes.bindMemory(to: UInt8.self).baseAddress, UInt32(bytes.count))
            try consume(bytes)
            written += count
        }

        let chunkSize = 128 * 1024
        var consumed: UInt64 = 0
        if member.method == 0 {
            guard member.size == member.compressedSize else { throw damaged }
            while consumed < member.compressedSize {
                try check()
                let bytes = try data(start + consumed, Int(min(UInt64(chunkSize), member.compressedSize - consumed)))
                try bytes.withUnsafeBytes(write)
                consumed += UInt64(bytes.count)
            }
        } else {
            var stream = z_stream()
            guard inflateInit2_(&stream, -MAX_WBITS, ZLIB_VERSION, Int32(MemoryLayout<z_stream>.size)) == Z_OK else {
                throw damaged
            }
            defer { inflateEnd(&stream) }
            var buffer = Data(count: chunkSize)
            var ended = false
            while consumed < member.compressedSize && !ended {
                try check()
                let bytes = try data(start + consumed, Int(min(UInt64(chunkSize), member.compressedSize - consumed)))
                consumed += UInt64(bytes.count)
                try bytes.withUnsafeBytes { input in
                    stream.next_in = UnsafeMutablePointer(mutating: input.bindMemory(to: UInt8.self).baseAddress)
                    stream.avail_in = UInt32(input.count)
                    repeat {
                        let status = buffer.withUnsafeMutableBytes { output in
                            stream.next_out = output.bindMemory(to: UInt8.self).baseAddress
                            stream.avail_out = UInt32(chunkSize)
                            return inflate(&stream, Z_NO_FLUSH)
                        }
                        ended = status == Z_STREAM_END
                        guard status == Z_OK || ended || (status == Z_BUF_ERROR && stream.avail_in == 0) else { throw damaged }
                        let produced = chunkSize - Int(stream.avail_out)
                        try buffer.withUnsafeBytes { bytes in
                            try write(UnsafeRawBufferPointer(rebasing: bytes[..<produced]))
                        }
                    } while !ended && (stream.avail_in > 0 || stream.avail_out == 0)
                    if ended && stream.avail_in != 0 { throw damaged }
                }
            }
            guard ended, consumed == member.compressedSize else { throw damaged }
        }
        guard written == member.size, crc == member.crc else { throw damaged }
    }
}

private extension Data {
    func u16(_ i: Int) -> UInt16 { UInt16(self[i]) | UInt16(self[i + 1]) << 8 }
    func u32(_ i: Int) -> UInt32 { UInt32(u16(i)) | UInt32(u16(i + 2)) << 16 }
    func u64(_ i: Int) -> UInt64 { UInt64(u32(i)) | UInt64(u32(i + 4)) << 32 }
}
