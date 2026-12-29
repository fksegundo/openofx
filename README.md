<p align="center">
  <img src="docs/logo.svg" alt="OpenOFX Logo" width="88" height="88" />
</p>

<h1 align="center">OpenOFX</h1>

<p align="center">
  Conversor, visualizador e editor <strong>open source (MIT)</strong> para extratos bancários e faturas de cartão de crédito em <strong>.NET 10</strong>.<br/>
  Interface Web focada em privacidade (Blazor WebAssembly + SSR) + API REST stateless.
</p>

<p align="center">
  <a href="https://openofx.filonsegundo.com"><img src="https://img.shields.io/badge/Live%20Demo-openofx.filonsegundo.com-0f766e?style=flat-square" alt="Live Demo" /></a>
  <a href="https://openofx.filonsegundo.com/api/docs"><img src="https://img.shields.io/badge/API%20Docs-OpenAPI%20%2F%20Scalar-0f172a?style=flat-square" alt="API Docs" /></a>
  <a href="https://github.com/fksegundo/openofx/actions/workflows/ci.yml"><img src="https://github.com/fksegundo/openofx/actions/workflows/ci.yml/badge.svg" alt="CI" /></a>
  <img src="https://img.shields.io/badge/.NET-10.0-512bd4?style=flat-square" alt=".NET 10" />
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-green?style=flat-square" alt="License MIT" /></a>
</p>

<p align="center">
  <img src="docs/screenshot.png" alt="Interface do OpenOFX" width="900" />
</p>

---

## Principais Recursos
- **Conversão bidirecional:** `PDF`, `OFX`, `CSV` e `XLSX` em qualquer direção.
- **Upload múltiplo + senha individual:** envie vários arquivos de uma vez, desbloqueie PDFs protegidos individualmente e baixe em lote (`.zip` automático acima de 5 arquivos) ou agrupados em um único OFX.
- **OCR integrado:** fallback automático para PDFs gerados como imagem (via `PDF.js` + `Tesseract.js` no navegador e `pdftoppm` + `tesseract` na API/Docker).
- **OFX configurável:** `OFX 1.02 SGML` (Conta Azul, Omie, Domínio, Bling, Nibo), `OFX 1.03 SGML` e `OFX 2.2 XML` (GnuCash, Actual, Firefly III), escolha de encoding (`Windows-1252`, `UTF-8`, `ASCII`), `FITID` determinístico e opção de exportar fatura de cartão como conta corrente.
- **Privacidade e Segurança:** processamento 100% em memória, zero banco de dados, zero persistência de arquivos e rate limiting por IP na API (`30 req/min` na conversão e `5 req/min` no feedback).

## Bancos Suportados (Conta Corrente e Cartão)
- **Banco do Brasil (`001`)**
- **Caixa Econômica Federal (`104`)**
- **Santander (`033`)**
- **Itaú (`341`)**
- **Nubank (`260`)**
- **Stone (`197`)**
- **Mercado Pago (`323`)**
- **Fallback heurístico genérico** para outros bancos

## Como Rodar Localmente

Requer **.NET 10 SDK**.

```bash
dotnet run --project src/OpenOfx.Web/OpenOfx.Web
```

- **Interface Web:** `http://localhost:5000` (ou a porta exibida no terminal)
- **Documentação da API (OpenAPI/Scalar):** `/api/docs`

### Configuração opcional do bot de Feedback (Triagem Privada)
Para que os relatos enviados pelo botão **"Pedir um banco / Reportar problema"** abram issues automaticamente em um **repositório privado** (protegendo o e-mail opcional do usuário):

```bash
export OPENOFX_GITHUB_TOKEN="<token_bot_com_issues_write>"
export OPENOFX_GITHUB_REPO="fksegundo/openofx-inbox"
```

## Docker
Usando a imagem publicada no GitHub Container Registry:
```bash
docker run -p 8080:8080 ghcr.io/fksegundo/openofx:latest
```

Ou construindo localmente:
```bash
docker build -t openofx .
docker run -p 8080:8080 openofx
```

## Testes
```bash
dotnet test OpenOfx.slnx
```

## Contato
- **Demo:** https://openofx.filonsegundo.com
- **GitHub:** https://github.com/fksegundo/openofx
- **LinkedIn:** https://www.linkedin.com/in/fksegundo

## Licença
MIT — veja [LICENSE](LICENSE).
