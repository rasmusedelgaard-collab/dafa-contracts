Tesseract language data for text recognition (OCR) of scanned PDFs: English (`eng`), Danish (`dan`),
German (`deu`), Swedish (`swe`), Norwegian (`nor`), Polish (`pol`) and Italian (`ita`),
"fast" models from https://github.com/tesseract-ocr/tessdata_fast (Apache License 2.0).
Copied to the output and publish folders; the path can be changed with `Ocr:TessdataPath` and the
languages with `Ocr:Languages` (default `eng+dan+deu+swe+nor+pol+ita`).

The first scanned page is read in English, the document's language is told from that text
(`ContractLexicon.DetectLanguage`), and every page is then read with that language plus English.

To add a language: put its `.traineddata` file here, add it to `Ocr:Languages`, and add its words to
`ContractLexicon` (stop words for detection, month names, labels) and `ContractLexicon.TesseractNames`.
