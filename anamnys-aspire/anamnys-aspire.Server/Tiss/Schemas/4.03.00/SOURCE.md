# TISS 4.03.00 schema files — source

Official ANS (Agência Nacional de Saúde Suplementar) schema files of the TISS communication component, version
**4.03.00**, copied unmodified (byte-identical; `.gitattributes` marks this folder `-text` so git never converts line
endings). Do not edit these files: a new TISS version goes into a new folder.

- Page: https://www.gov.br/ans/pt-br/assuntos/prestadores/padrao-para-troca-de-informacao-de-saude-suplementar-2013-tiss/padrao-tiss-setembro-2026
  ("Padrão TISS – Setembro/2026", the version in force on the download date; "Componente de Comunicação 04.03.00 e 01.06.00")
- Download: https://www.gov.br/ans/pt-br/assuntos/prestadores/padrao-para-troca-de-informacao-de-saude-suplementar-2013-tiss/PadroTISSComunicao_202511.zip
- Zip SHA-256: `db8640e1c3b87085892f54f838bfcea9934439ff365798c8428559f88c13d62d` (102 554 bytes)
- Folder in the zip: `Padrão TISS Comunicação 040300/` (the `.wsdl` files and the 01.06.00 monitoring schemas are not copied)
- Download date: 2026-11-29

| File | SHA-256 |
|---|---|
| tissAssinaturaDigital_v1.01.xsd | 8567690a0eb05b9681fdc575ca7c867f75bf5cb33573175b8d333617ef035221 |
| tissComplexTypesV4_03_00.xsd | 83a24d606620cd3907c5cd574a71bf9c4411a2ec9e0510979f44293fe7c5956a |
| tissGuiasV4_03_00.xsd | 587f0b6bac24175c50635ede52356cab00ff1ae28b550adc42e3a7f03cf605c7 |
| tissSimpleTypesV4_03_00.xsd | d854debf58ac2d96194f72db95315ef2d102de57aeaf0388512f242824fdc794 |
| tissV4_03_00.xsd | d4c421c7e3cf936551b70d6bd794a419867b6daea554d557b4d928363c54044c |
| tissWebServicesV4_03_00.xsd | 3044f18d2e984910c7670e3357724c2f5798d64cc4ab5919094389a3f01bce02 |
| xmldsig-core-schema.xsd | b6388292d746c6cc8f932ce3b6bf7c7fc0bf6cba58ec385b38988887bcf5fdbb |

The batch message (`mensagemTISS`) is declared in `tissV4_03_00.xsd`, which includes the simple, complex and guide
types and imports `xmldsig-core-schema.xsd`. `xmldsig-core-schema.xsd` carries an internal DTD subset (entity
declarations), so a reader must allow DTD parsing and must not fetch the external DTD it names (no network at runtime).
