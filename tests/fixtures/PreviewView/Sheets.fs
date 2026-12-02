module PreviewView.Sheets

/// Two declarations of one stylesheet name.
type Twice =
    static member Css() = ".a { color: red }"
    static member Css(_: int) = ".b { color: blue }"

module Themed =
    let Css = ".t { color: green }"
