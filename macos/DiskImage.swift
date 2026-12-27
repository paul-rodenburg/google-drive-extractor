// Draws the disk image background for normal and Retina screens. Usage: swift DiskImage.swift output.tiff
import AppKit

let size = NSSize(width: 640, height: 400)
let pages = [1, 2].map { scale -> NSBitmapImageRep in
    let page = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: Int(size.width) * scale, pixelsHigh: Int(size.height) * scale, bitsPerSample: 8,
                                samplesPerPixel: 4, hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0)!
    page.size = size
    NSGraphicsContext.saveGraphicsState()
    NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: page)
    NSGradient(starting: NSColor(white: 0.99, alpha: 1), ending: NSColor(red: 0.89, green: 0.92, blue: 0.97, alpha: 1))!
        .draw(in: NSRect(origin: .zero, size: size), angle: -90)
    // Icon centers are 190 points from the top.
    let y = size.height - 190
    let arrow = NSBezierPath()
    arrow.move(to: NSPoint(x: 284, y: y))
    arrow.line(to: NSPoint(x: 354, y: y))
    arrow.move(to: NSPoint(x: 332, y: y + 22))
    arrow.line(to: NSPoint(x: 356, y: y))
    arrow.line(to: NSPoint(x: 332, y: y - 22))
    arrow.lineWidth = 7
    arrow.lineCapStyle = .round
    arrow.lineJoinStyle = .round
    NSColor(red: 0.35, green: 0.5, blue: 0.75, alpha: 0.75).setStroke()
    arrow.stroke()
    NSGraphicsContext.restoreGraphicsState()
    return page
}
try NSBitmapImageRep.tiffRepresentationOfImageReps(in: pages)!.write(to: URL(fileURLWithPath: CommandLine.arguments[1]))
