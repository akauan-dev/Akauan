# Akauan

Navegador leve para Windows, feito para gastar pouco processador e pouca memória.
Usa o motor do Microsoft Edge (WebView2, Chromium) com uma interface própria, enxuta.

O nome vem do tupi: acauã é o falcão-acauã, e uma das leituras do nome é "ligeiro, veloz".

Interface em português e inglês: segue o idioma do Windows e pode ser trocada em Configurações > Geral > Idioma.

> **English:** Akauan is a lightweight browser for Windows built to use little CPU and memory. It runs on the
> Microsoft Edge engine (WebView2) with its own lean interface, available in English and Portuguese (it follows
> the Windows language; change it in Settings > General > Language). Website: https://akauan.app

## Destaques

- Bloqueio de anúncios e rastreadores com as listas EasyList, AdGuard e uBlock Origin
- Abas em segundo plano congeladas e janela coberta sem desenhar a página, para poupar processador
- Modo leitura, editor de PDF, tela dividida e janela anônima
- Senhas e cartões guardados no próprio computador, protegidos pelo Windows
- Importação de favoritos e histórico do Edge, Chrome, Brave e Firefox

## Baixar

- Microsoft Store: [apps.microsoft.com/detail/9MZDKS61C53P](https://apps.microsoft.com/detail/9MZDKS61C53P)
- Versão para extrair e usar: veja a seção **Releases** deste repositório.
- Instruções de instalação e uso: [LEIA-ME.txt](LEIA-ME.txt) (em inglês: [README.txt](README.txt)).

Requer Windows 10 ou 11 (64 bits), com o .NET Framework 4.8 e o WebView2 Runtime, que já vêm no Windows 11.

## Compilar

1. Visual Studio 2022 ou mais novo, com a carga "Desenvolvimento para desktop com .NET".
2. Abra `Akauan.sln` e compile o projeto `Akauan` em Release | x64.

Também compila pela linha de comando: `dotnet build Akauan.csproj -c Release`.

Traduções: o texto em português, no código, é a chave (`L.T("Fechar")`). As traduções ficam em
`idiomas/en.txt` (interface) e `idiomas/en.js.txt` (textos dos scripts das páginas). Texto sem tradução
aparece em português.

O projeto `Loja/Akauan.Loja.wapproj` gera o pacote MSIX da Microsoft Store
(passo a passo em [Loja/COMO-PUBLICAR.txt](Loja/COMO-PUBLICAR.txt)).

## Licença

Copyright (C) 2026 Os autores do Akauan.

O Akauan é software livre, distribuído sob a GNU General Public License, versão 3 ou posterior
([LICENSE.txt](LICENSE.txt)). Componentes e listas de terceiros, com suas licenças, estão em
[THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
