# ADR 0002 – individuell live delay

Datum: 2026-10-25. Status: bindande användartillägg. Har företräde framför tidigare avsaknad av delaykrav.

Användaren upplever att en Sony-soundbar spelar senare på grund av intern post-processing och vill kunna fördröja de andra mottagarna under pågående lyssning.

Beslut: extra individuell delay per logisk mottagare/stereopar, 0–1000 ms i 5 ms steg, vertikalt upp/ned-reglage med synligt ms-värde. Både ökning och minskning ska tillämpas live utan paus eller omstart. Implementationen får inte använda FLUSH, ny session eller avsiktlig tyst lucka för att ändra delay. Negativ kompensation ingår inte.

Designkonsekvens: runtime-kapabel motor/adapter, separata begränsade mottagarbuffertar eller likvärdigt timingstöd och mjuk signalövergång krävs. Begärt och faktiskt tillämpat värde skiljs vid övergång. En statisk offsetparameter vid programstart räcker inte. Gemensam protokollsynk ska finnas kvar; användaroffset kompenserar akustisk efterbehandling ovanpå denna.

P05D är eget ansvar och egen PR. P01 förbereder modell/gränssnitt. P02 bedömer motorkapaciteten. P05D verifierar faktisk signal och lyssning under pågående musik. P06 levererar slutligt UI. Exakt Sony-modell och rum är ännu okända.
