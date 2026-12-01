module PreviewView.Sheets

/// Two declarations of one stylesheet name.
type Twice =
    static member Style() = ".a { color: red }"
    static member Style(_: int) = ".b { color: blue }"
