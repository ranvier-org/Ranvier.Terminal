module MonitorCapture

open System.Drawing
open System.Drawing.Imaging
open System.Drawing.Text
open System.IO
open System.Text.Json

[<EntryPoint>]
let main args =
    use doc=JsonDocument.Parse(File.ReadAllBytes args[0])
    let width=doc.RootElement.GetProperty("Width").GetInt32()
    let height=doc.RootElement.GetProperty("Height").GetInt32()
    let cells=doc.RootElement.GetProperty("Cells").EnumerateArray() |> Seq.toArray
    use image=new Bitmap(width*10,height*24)
    use gfx=Graphics.FromImage(image)
    use font=new Font("Consolas",16.f,FontStyle.Regular,GraphicsUnit.Pixel)
    use format=StringFormat.GenericTypographic.Clone() :?> StringFormat
    format.FormatFlags <- format.FormatFlags ||| StringFormatFlags.NoClip
    gfx.TextRenderingHint <- TextRenderingHint.AntiAliasGridFit
    let brush (cell:JsonElement) (key:string)=new SolidBrush(ColorTranslator.FromHtml(cell.GetProperty(key).GetString()))
    let xy i=single (i%width*10),single (i/width*24)
    for i in 0..cells.Length-1 do
        let x,y=xy i
        use bg=brush cells[i] "Background"
        gfx.FillRectangle(bg,x,y,10.f,24.f)
    for i in 0..cells.Length-1 do
        let cell=cells[i]
        let glyph=cell.GetProperty("Glyph").GetString()
        if cell.GetProperty("Width").GetInt32()<>0 && glyph<>" " then
            let x,y=xy i
            use fg=brush cell "Foreground"
            match glyph with
            | "▄" -> gfx.FillRectangle(fg,x,y+12.f,10.f,12.f)
            | "█" -> gfx.FillRectangle(fg,x,y,10.f,24.f)
            | "─" | "│" | "╭" | "╮" | "╰" | "╯" | "┤" | "├" ->
                use pen=new Pen(fg.Color,1.f)
                let mx,my=x+5.f,y+12.f
                if "─╮╯┤".Contains glyph then gfx.DrawLine(pen,x,my,mx,my)
                if "─╭╰├".Contains glyph then gfx.DrawLine(pen,mx,my,x+10.f,my)
                if "│╰╯┤├".Contains glyph then gfx.DrawLine(pen,mx,y,mx,my)
                if "│╭╮┤├".Contains glyph then gfx.DrawLine(pen,mx,my,mx,y+24.f)
            | _ -> gfx.DrawString(glyph,font,fg,x,y+2.f,format)
    image.Save(args[1],ImageFormat.Png)
    0
