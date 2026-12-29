# Contribuindo com o OpenOFX

## Como adicionar suporte a um novo banco ou layout PDF

1. **Nunca commite extratos reais.** Use dados fictícios ou anonimizados.
2. Crie uma nova classe em `src/OpenOfx.Core/Pdf/Parsers/<NomeDoBanco>/` implementando `IBankPdfParser`:
   - `Info`: informe `Id`, código COMPE (`BankCode`), nome, `StatementKind` (`BankAccount` ou `CreditCard`) e `DisplayName`.
   - `ScoreMatch(PdfLayoutDocument document)`: retorne uma pontuação `0..100` identificando de forma segura o layout.
   - `Parse(PdfLayoutDocument document)`: use `document.Pages` / `line.Y` / `line.Words` (com coordenadas X/Y extraídas pelo `PdfPig`) para reconstruir os lançamentos e saldos.
3. Registre o novo parser em `src/OpenOfx.Core/Pdf/Parsers/BankPdfParserRegistry.cs`.
4. Adicione testes unitários sintéticos em `tests/OpenOfx.Core.Tests/` verificando detecção, extração de lançamentos e conferência de saldo (`BalanceValidator`).
5. Rode `dotnet test OpenOfx.slnx` antes de abrir o Pull Request.
