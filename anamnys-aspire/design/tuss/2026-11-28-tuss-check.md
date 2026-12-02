# Conferência TUSS (D-04) — Tabela 22 × catálogo `TussProcedures`

<!-- Gerado por tools/tuss-check (dotnet run -c Release -- check). Não editar à mão: rodar de novo. -->

Para o usuário validar (Group F "com ressalva", decisão D-04): os códigos vêm de tabelas de operadora e da própria Tabela 22; só os confirmados aqui (existem, vigentes, do psicólogo ou do fisioterapeuta, e escolhidos pelo usuário) são semeados. Os demais ficam listados, não semeados.

## Fonte

- Release TUSS: **202609** (Padrão TISS – Setembro/2026, versão vigente na data da conferência)
- Página: https://www.gov.br/ans/pt-br/assuntos/prestadores/padrao-para-troca-de-informacao-de-saude-suplementar-2013-tiss/padrao-tiss-setembro-2026
- Download: https://www.ans.gov.br/arquivos/extras/tiss/Padrao_TISS_Representacao_de_Conceitos_em_Saude_202609.zip
- SHA-256 do zip: `7f3d7a9794a8929fddd6f13af26dd9496087bf8b8670f275bd7ecd9a2f64172d`
- Arquivo no zip: `Padrao_TISS_Representacao_de_Conceitos_em_Saude_202609/TUSS 22 - PROCEDIMENTOS E EVENTOS EM SAÚDE - VERSÃO 202609.xlsx` (SHA-256 `d64d044efa4367a1e932ec28bd2dfea92d2288c914622c9b5b9bf76724892dbb`), planilha `Tab 22  VERSÃO 202609`
- Linhas de código na Tabela 22: 5969
- Data de referência para "vigente": 2026-11-29
- Reproduzir (de `anamnys-aspire/`): `curl -L -C - -o tuss.zip https://www.ans.gov.br/arquivos/extras/tiss/Padrao_TISS_Representacao_de_Conceitos_em_Saude_202609.zip` (repetir até completar; o servidor da ANS interrompe), depois `dotnet run -c Release --project tools/tuss-check -- check tuss.zip design/tuss/2026-11-28-tuss-check.md 2026-11-29`

## Candidatos

| Código | Descrição ANS (exata) | Início vigência | Fim vigência | Fim implantação | Status | Profissão | Semeado | Origem | Observação |
|---|---|---|---|---|---|---|---|---|---|
| 20104197 | Sessão de psicoterapia de casal | 2009-02-13 | — | 2010-10-15 | vigente | medicine | não | Tabela 22 (palavra-chave) | Procedimento médico (grupo 2010): não é do psicólogo/fisioterapeuta; não semeado, decisão do usuário 2026-11-29. |
| 20104200 | Sessão de psicoterapia de grupo (por paciente) | 2009-02-13 | — | 2010-10-15 | vigente | medicine | não | Tabela 22 (palavra-chave) | Procedimento médico (grupo 2010): não é do psicólogo/fisioterapeuta; não semeado, decisão do usuário 2026-11-29. |
| 20104219 | Sessão de psicoterapia individual | 2009-02-13 | — | 2010-10-15 | vigente | medicine | não | Tabela 22 (palavra-chave) | Procedimento médico (grupo 2010): não é do psicólogo/fisioterapeuta; não semeado, decisão do usuário 2026-11-29. |
| 20104227 | Sessão de psicoterapia infantil | 2009-02-13 | — | 2010-10-15 | vigente | medicine | não | Tabela 22 (palavra-chave) | Procedimento médico (grupo 2010): não é do psicólogo/fisioterapeuta; não semeado, decisão do usuário 2026-11-29. |
| 50000144 | Consulta ambulatorial em fisioterapia | 2012-10-10 | — | 2014-08-31 | vigente | physiotherapy | sim | spec §4 (tabela de operadora) | Consulta ambulatorial. |
| 50000160 | Atendimento fisioterapêutico ambulatorial ao paciente com disfunção decorrente de alterações do sistema músculo-esquelético | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | sim | spec §4 (faixa 500001xx–500003xx) | Atendimento ambulatorial. |
| 50000195 | Atendimento fisioterapêutico ambulatorial ao paciente com disfunção decorrente de queimaduras | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | sim | spec §4 (faixa 500001xx–500003xx) | Atendimento ambulatorial. |
| 50000209 | Atendimento fisioterapêutico ambulatorial ao paciente com disfunção decorrente de alterações do sistema linfático e/ou vascular periférico | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | sim | spec §4 (faixa 500001xx–500003xx) | Atendimento ambulatorial. |
| 50000217 | Atendimento fisioterapêutico ambulatorial no pré e pós cirúrgico e em recuperação de tecidos | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | sim | spec §4 (faixa 500001xx–500003xx) | Atendimento ambulatorial. |
| 50000233 | Atendimento fisioterapêutico ambulatorial para alterações inflamatórias e ou degenerativas do aparelho genito-urinário e reprodutor, e/ou proctológico | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | sim | spec §4 (faixa 500001xx–500003xx) | Atendimento ambulatorial. |
| 50000241 | Consulta domiciliar em fisioterapia | 2012-10-10 | — | 2014-08-31 | vigente | physiotherapy | sim | Tabela 22 (palavra-chave) | Consulta domiciliar; decisão do usuário 2026-11-29. |
| 50000250 | Atendimento fisioterapêutico domiciliar ao paciente com disfunção decorrente de lesão do sistema nervoso central e/ou periférico | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | sim | Tabela 22 (palavra-chave) | Atendimento domiciliar; decisão do usuário 2026-11-29. |
| 50000268 | Atendimento fisioterapêutico domiciliar ao paciente com disfunção decorrente de alterações do sistema músculo-esquelético | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | sim | Tabela 22 (palavra-chave) | Atendimento domiciliar; decisão do usuário 2026-11-29. |
| 50000276 | Atendimento fisioterapêutico domiciliar ao paciente com disfunção decorrente de alterações no sistema respiratório | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | sim | Tabela 22 (palavra-chave) | Atendimento domiciliar; decisão do usuário 2026-11-29. |
| 50000284 | Atendimento fisioterapêutico domiciliar ao paciente com disfunção decorrente de alterações do sistema cardiovascular | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | sim | Tabela 22 (palavra-chave) | Atendimento domiciliar; decisão do usuário 2026-11-29. |
| 50000292 | Atendimento fisioterapêutico domiciliar ao paciente com disfunção decorrente de queimaduras | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | sim | Tabela 22 (palavra-chave) | Atendimento domiciliar; decisão do usuário 2026-11-29. |
| 50000306 | Atendimento fisioterapêutico domiciliar ao paciente com disfunção decorrente de alterações do sistema linfático e/ou vascular periférico | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | sim | Tabela 22 (palavra-chave) | Atendimento domiciliar; decisão do usuário 2026-11-29. |
| 50000314 | Atendimento fisioterapêutico domiciliar no pré e pós cirúrgico e em recuperação de tecidos | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | sim | Tabela 22 (palavra-chave) | Atendimento domiciliar; decisão do usuário 2026-11-29. |
| 50000322 | Atendimento fisioterapêutico domiciliar por alterações endocrino-metabólicas | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | sim | Tabela 22 (palavra-chave) | Atendimento domiciliar; decisão do usuário 2026-11-29. |
| 50000330 | Atendimento fisioterapêutico domiciliar para alterações inflamatórias e ou degenerativas do aparelho genito-urinário, reprodutor e/ou proctológico | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | sim | Tabela 22 (palavra-chave) | Atendimento domiciliar; decisão do usuário 2026-11-29. |
| 50000349 | Consulta hospitalar em fisioterapia | 2012-10-10 | — | 2014-08-31 | vigente | physiotherapy | não | Tabela 22 (palavra-chave) | Hospitalar: não semeado, decisão do usuário 2026-11-29. |
| 50000365 | Atendimento fisioterapêutico hospitalar ao paciente com disfunção decorrente de alterações do sistema músculo-esquelético | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | não | Tabela 22 (palavra-chave) | Hospitalar: não semeado, decisão do usuário 2026-11-29. |
| 50000381 | Atendimento fisioterapêutico hospitalar ao paciente com disfunção decorrente de alterações do sistema cardiovascular | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | não | Tabela 22 (palavra-chave) | Hospitalar: não semeado, decisão do usuário 2026-11-29. |
| 50000390 | Atendimento fisioterapêutico hospitalar ao paciente com disfunção decorrente de queimaduras | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | não | Tabela 22 (palavra-chave) | Hospitalar: não semeado, decisão do usuário 2026-11-29. |
| 50000403 | Atendimento fisioterapêutico hospitalar ao paciente com disfunção decorrente de alterações do sistema linfático e/ou vascular periférico | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | não | Tabela 22 (palavra-chave) | Hospitalar: não semeado, decisão do usuário 2026-11-29. |
| 50000411 | Atendimento fisioterapêutico hospitalar no pré e pós cirúrgico e em recuperação de tecidos | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | não | Tabela 22 (palavra-chave) | Hospitalar: não semeado, decisão do usuário 2026-11-29. |
| 50000420 | Atendimento fisioterapêutico hospitalar por alterações endocrino-metabólicas | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | não | Tabela 22 (palavra-chave) | Hospitalar: não semeado, decisão do usuário 2026-11-29. |
| 50000446 | Reeducação Postural Global | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | não | Tabela 22 (faixa 5000xxxx, sem a palavra fisioterapia) | Técnica específica (RPG): não semeado, decisão do usuário 2026-11-29. |
| 50000454 | Atendimento fisioterapêutico hospitalar para alterações inflamatórias e ou degenerativas do aparelho genito-urinário, reprodutor e/ou proctológico | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | não | Tabela 22 (palavra-chave) | Hospitalar: não semeado, decisão do usuário 2026-11-29. |
| 50000462 | — | — | — | — | não encontrado | psychology | não | spec §4 (tabela de operadora) | Candidato da operadora. |
| 50000470 | Sessão de psicoterapia individual por psicólogo | 2012-10-10 | — | 2014-08-31 | vigente | psychology | sim | spec §4 (tabela de operadora) | Sessão individual. |
| 50000489 | Sessão de psicoterapia em grupo por psicólogo | 2012-10-10 | — | 2014-08-31 | vigente | psychology | sim | spec §4 (tabela de operadora) | Sessão em grupo. |
| 50000497 | Sessão de psicoterapia em casal por psicólogo | 2012-10-10 | — | 2014-08-31 | vigente | psychology | sim | spec §4 (casal/família, se presente) | Sessão de casal. |
| 50000500 | Sessão de psicoterapia familiar por psicólogo | 2012-10-10 | — | 2014-08-31 | vigente | psychology | sim | spec §4 (casal/família, se presente) | Sessão familiar. |
| 50000519 | Acompanhamento e reabilitação profissional por psicólogo | 2012-10-10 | — | 2014-08-31 | vigente | psychology | não | Tabela 22 (palavra-chave) | Reabilitação profissional: não semeado, decisão do usuário 2026-11-29. |
| 50000713 | Atendimento fisioterapêutico ambulatorial ao paciente independente ou com dependência parcial, com disfunção decorrente de lesão do sistema nervoso central e/ou periférico | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | sim | Tabela 22 (palavra-chave) | Atendimento ambulatorial (fora da faixa 500001xx–500003xx da spec). |
| 50000730 | Atendimento fisioterapêutico ambulatorial individual ao paciente com disfunção decorrente de alterações no sistema respiratório | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | sim | Tabela 22 (palavra-chave) | Atendimento ambulatorial individual (fora da faixa da spec). |
| 50000748 | Atendimento fisioterapêutico ambulatorial em grupo aos pacientes com disfunção decorrente de alterações no sistema respiratório | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | sim | Tabela 22 (palavra-chave) | Atendimento ambulatorial em grupo (fora da faixa da spec). |
| 50000756 | Atendimento fisioterapêutico ambulatorial individual ao paciente com disfunção decorrente de alterações do sistema cardiovascular | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | sim | Tabela 22 (palavra-chave) | Atendimento ambulatorial individual (fora da faixa da spec). |
| 50000764 | Atendimento fisioterapêutico ambulatorial em grupo aos pacientes com disfunção decorrente de alterações do sistema cardiovascular | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | sim | Tabela 22 (palavra-chave) | Atendimento ambulatorial em grupo (fora da faixa da spec). |
| 50000772 | Atendimento fisioterapêutico ambulatorial individual por alterações endocrino-metabólicas | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | sim | Tabela 22 (palavra-chave) | Atendimento ambulatorial individual (fora da faixa da spec). |
| 50000780 | Atendimento fisioterapêutico ambulatorial em grupo por alterações endocrino-metabólicas | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | sim | Tabela 22 (palavra-chave) | Atendimento ambulatorial em grupo (fora da faixa da spec). |
| 50000799 | Atendimento fisioterapêutico hospitalar ao paciente independente ou com dependência parcial, com disfunção decorrente de lesão do sistema nervoso central e/ou periférico | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | não | Tabela 22 (palavra-chave) | Hospitalar: não semeado, decisão do usuário 2026-11-29. |
| 50000802 | Atendimento fisioterapêutico hospitalar ao paciente dependente com disfunção decorrente de lesão do sistema nervoso central e/ou periférico | 2016-01-01 | 2026-12-31 | 2016-03-31 | vigente | physiotherapy | não | Tabela 22 (palavra-chave) | Hospitalar: não semeado, decisão do usuário 2026-11-29. |
| 50000810 | Atendimento fisioterapêutico hospitalar ao paciente com disfunção decorrente de alterações no sistema respiratório com assistência ventilatória. | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | não | Tabela 22 (palavra-chave) | Hospitalar: não semeado, decisão do usuário 2026-11-29. |
| 50000829 | Atendimento fisioterapêutico hospitalar ao paciente com disfunção decorrente de alterações no sistema respiratório sem assistência ventilatória | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | não | Tabela 22 (palavra-chave) | Hospitalar: não semeado, decisão do usuário 2026-11-29. |
| 50000837 | Fisioterapia aquatica individual (Hidroterapia) | 2016-01-15 | — | 2016-04-15 | vigente | physiotherapy | não | Tabela 22 (palavra-chave) | Técnica específica (hidroterapia): não semeado, decisão do usuário 2026-11-29. |
| 50000845 | Fisioterapia aquatica em grupo (Hidroterapia) | 2016-01-15 | — | 2016-04-15 | vigente | physiotherapy | não | Tabela 22 (palavra-chave) | Técnica específica (hidroterapia): não semeado, decisão do usuário 2026-11-29. |
| 50000853 | Atendimento Fisioterapêutico individual em Pilates | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | não | Tabela 22 (palavra-chave) | Técnica específica (Pilates): não semeado, decisão do usuário 2026-11-29. |
| 50000861 | Atendimento Fisioterapêutico em grupo em Pilates | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | não | Tabela 22 (palavra-chave) | Técnica específica (Pilates): não semeado, decisão do usuário 2026-11-29. |
| 50000870 | Atendimento Fisioterapêutico em Quiropraxia | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | não | Tabela 22 (palavra-chave) | Técnica específica (quiropraxia): não semeado, decisão do usuário 2026-11-29. |
| 50001000 | Atendimento fisioterapêutico hospitalar ao paciente com disfunção decorrente de alterações no sistema respiratório sem Assistência Ventilatória Mecânica. | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | não | Tabela 22 (palavra-chave) | Hospitalar: não semeado, decisão do usuário 2026-11-29. |
| 50001019 | Atendimento fisioterapêutico hospitalar ao paciente com disfunção decorrente de alterações no sistema respiratório com Assistência Ventilatória Mecânica. | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | não | Tabela 22 (palavra-chave) | Hospitalar: não semeado, decisão do usuário 2026-11-29. |
| 50001043 | Atendimento fisioterapêutico hospitalar ao paciente com dependência parcial com disfunção decorrente de lesão do sistema nervoso central e/ou periférico | 2016-01-01 | 2026-12-31 | 2016-03-31 | vigente | physiotherapy | não | Tabela 22 (palavra-chave) | Hospitalar: não semeado, decisão do usuário 2026-11-29. |
| 50001051 | Atendimento fisioterapêutico hospitalar ao paciente com dependência total com disfunção decorrente de lesão do sistema nervoso central e/ou periférico | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | não | Tabela 22 (palavra-chave) | Hospitalar: não semeado, decisão do usuário 2026-11-29. |
| 50001078 | Atendimento fisioterapêutico ambulatorial ao paciente com dependência total com disfunção decorrente de lesão do sistema nervoso central e/ou periférico | 2016-01-01 | — | 2016-03-31 | vigente | physiotherapy | sim | Tabela 22 (palavra-chave) | Atendimento ambulatorial (fora da faixa da spec). |
| 50001183 | Sessão em psicologia individual | 2021-04-01 | — | 2021-06-30 | vigente | psychology | sim | Tabela 22 (palavra-chave) | Sessão em psicologia (não psicoterapia); decisão do usuário 2026-11-29. |
| 50001191 | Sessão em psicologia em grupo | 2021-04-01 | — | 2021-06-30 | vigente | psychology | sim | Tabela 22 (palavra-chave) | Sessão em psicologia em grupo; decisão do usuário 2026-11-29. |
| 50001221 | CONSULTA AMBULATORIAL EM PSICOLOGIA | 2023-10-01 | — | 2023-12-31 | vigente | psychology | sim | Tabela 22 (palavra-chave) | Consulta ambulatorial do psicólogo na Tabela 22 vigente. |
| 50001230 | CONSULTA HOSPITALAR EM PSICOLOGIA | 2023-10-01 | — | 2023-12-31 | vigente | psychology | não | Tabela 22 (palavra-chave) | Hospitalar: não semeado, decisão do usuário 2026-11-29. |
| 50001248 | CONSULTA DOMICILIAR EM PSICOLOGIA | 2023-10-01 | — | 2023-12-31 | vigente | psychology | sim | Tabela 22 (palavra-chave) | Consulta domiciliar; decisão do usuário 2026-11-29. |

## Decisão do usuário

Validado pelo usuário em 2026-11-29 (D-04):

- **Semear:** os 19 códigos confirmados na primeira conferência (consulta ambulatorial e psicoterapia individual/grupo/casal/família do psicólogo; consulta e atendimentos ambulatoriais do fisioterapeuta), mais as sessões em psicologia 50001183 e 50001191 e **todos os códigos domiciliares** do relatório (psicologia 50001248; fisioterapia 50000241 e todos os atendimentos domiciliares 500002xx–500003xx).
- **Não semear:** RPG (50000446), Pilates (50000853, 50000861), quiropraxia (50000870), hidroterapia (50000837, 50000845), todos os códigos hospitalares, 50000519 (reabilitação profissional) e os códigos médicos 2010xxxx.
- 50000462 continua fora: não existe na Tabela 22 vigente.

## Diferenças (geradas)

- **50000241** "Consulta domiciliar em fisioterapia": não estava entre os candidatos da spec; achado na Tabela 22 e semeado.
- **50000250** "Atendimento fisioterapêutico domiciliar ao paciente com disfunção decorrente de lesão do sistema nervoso central e/ou periférico": não estava entre os candidatos da spec; achado na Tabela 22 e semeado.
- **50000268** "Atendimento fisioterapêutico domiciliar ao paciente com disfunção decorrente de alterações do sistema músculo-esquelético": não estava entre os candidatos da spec; achado na Tabela 22 e semeado.
- **50000276** "Atendimento fisioterapêutico domiciliar ao paciente com disfunção decorrente de alterações no sistema respiratório": não estava entre os candidatos da spec; achado na Tabela 22 e semeado.
- **50000284** "Atendimento fisioterapêutico domiciliar ao paciente com disfunção decorrente de alterações do sistema cardiovascular": não estava entre os candidatos da spec; achado na Tabela 22 e semeado.
- **50000292** "Atendimento fisioterapêutico domiciliar ao paciente com disfunção decorrente de queimaduras": não estava entre os candidatos da spec; achado na Tabela 22 e semeado.
- **50000306** "Atendimento fisioterapêutico domiciliar ao paciente com disfunção decorrente de alterações do sistema linfático e/ou vascular periférico": não estava entre os candidatos da spec; achado na Tabela 22 e semeado.
- **50000314** "Atendimento fisioterapêutico domiciliar no pré e pós cirúrgico e em recuperação de tecidos": não estava entre os candidatos da spec; achado na Tabela 22 e semeado.
- **50000322** "Atendimento fisioterapêutico domiciliar por alterações endocrino-metabólicas": não estava entre os candidatos da spec; achado na Tabela 22 e semeado.
- **50000330** "Atendimento fisioterapêutico domiciliar para alterações inflamatórias e ou degenerativas do aparelho genito-urinário, reprodutor e/ou proctológico": não estava entre os candidatos da spec; achado na Tabela 22 e semeado.
- **50000446** "Reeducação Postural Global": vigente, listado mas não semeado — Técnica específica (RPG): não semeado, decisão do usuário 2026-11-29.
- **50000462** (consulta em psicologia, spec §4 (tabela de operadora)): não existe na Tabela 22 202609. Não semeado.
- **50000489**: rótulo da operadora "psicoterapia em grupo" ≠ descrição ANS "Sessão de psicoterapia em grupo por psicólogo" (semeado com a descrição ANS).
- **50000519** "Acompanhamento e reabilitação profissional por psicólogo": vigente, listado mas não semeado — Reabilitação profissional: não semeado, decisão do usuário 2026-11-29.
- **50000713** "Atendimento fisioterapêutico ambulatorial ao paciente independente ou com dependência parcial, com disfunção decorrente de lesão do sistema nervoso central e/ou periférico": não estava entre os candidatos da spec; achado na Tabela 22 e semeado.
- **50000730** "Atendimento fisioterapêutico ambulatorial individual ao paciente com disfunção decorrente de alterações no sistema respiratório": não estava entre os candidatos da spec; achado na Tabela 22 e semeado.
- **50000748** "Atendimento fisioterapêutico ambulatorial em grupo aos pacientes com disfunção decorrente de alterações no sistema respiratório": não estava entre os candidatos da spec; achado na Tabela 22 e semeado.
- **50000756** "Atendimento fisioterapêutico ambulatorial individual ao paciente com disfunção decorrente de alterações do sistema cardiovascular": não estava entre os candidatos da spec; achado na Tabela 22 e semeado.
- **50000764** "Atendimento fisioterapêutico ambulatorial em grupo aos pacientes com disfunção decorrente de alterações do sistema cardiovascular": não estava entre os candidatos da spec; achado na Tabela 22 e semeado.
- **50000772** "Atendimento fisioterapêutico ambulatorial individual por alterações endocrino-metabólicas": não estava entre os candidatos da spec; achado na Tabela 22 e semeado.
- **50000780** "Atendimento fisioterapêutico ambulatorial em grupo por alterações endocrino-metabólicas": não estava entre os candidatos da spec; achado na Tabela 22 e semeado.
- **50000802** "Atendimento fisioterapêutico hospitalar ao paciente dependente com disfunção decorrente de lesão do sistema nervoso central e/ou periférico": vigente, mas com fim de vigência marcado para 2026-12-31.
- **50000837** "Fisioterapia aquatica individual (Hidroterapia)": vigente, listado mas não semeado — Técnica específica (hidroterapia): não semeado, decisão do usuário 2026-11-29.
- **50000845** "Fisioterapia aquatica em grupo (Hidroterapia)": vigente, listado mas não semeado — Técnica específica (hidroterapia): não semeado, decisão do usuário 2026-11-29.
- **50000853** "Atendimento Fisioterapêutico individual em Pilates": vigente, listado mas não semeado — Técnica específica (Pilates): não semeado, decisão do usuário 2026-11-29.
- **50000861** "Atendimento Fisioterapêutico em grupo em Pilates": vigente, listado mas não semeado — Técnica específica (Pilates): não semeado, decisão do usuário 2026-11-29.
- **50000870** "Atendimento Fisioterapêutico em Quiropraxia": vigente, listado mas não semeado — Técnica específica (quiropraxia): não semeado, decisão do usuário 2026-11-29.
- **50001043** "Atendimento fisioterapêutico hospitalar ao paciente com dependência parcial com disfunção decorrente de lesão do sistema nervoso central e/ou periférico": vigente, mas com fim de vigência marcado para 2026-12-31.
- **50001078** "Atendimento fisioterapêutico ambulatorial ao paciente com dependência total com disfunção decorrente de lesão do sistema nervoso central e/ou periférico": não estava entre os candidatos da spec; achado na Tabela 22 e semeado.
- **50001183** "Sessão em psicologia individual": não estava entre os candidatos da spec; achado na Tabela 22 e semeado.
- **50001191** "Sessão em psicologia em grupo": não estava entre os candidatos da spec; achado na Tabela 22 e semeado.
- **50001221** "CONSULTA AMBULATORIAL EM PSICOLOGIA": não estava entre os candidatos da spec; achado na Tabela 22 e semeado.
- **50001248** "CONSULTA DOMICILIAR EM PSICOLOGIA": não estava entre os candidatos da spec; achado na Tabela 22 e semeado.

## Lista confirmada para semear (Task 3)

32 códigos. Colunas na ordem de `TussProcedures`: `Code, Description, Profession, TussTable, MinDurationMinutes, CheckedAgainst, Active`.
A Tabela 22 não traz duração (não há coluna de duração e a "Descrição Detalhada" está vazia nestes códigos), então `MinDurationMinutes` é `NULL`.

```sql
    ('50000144', 'Consulta ambulatorial em fisioterapia', 'physiotherapy', '22', NULL, '202609', true),
    ('50000160', 'Atendimento fisioterapêutico ambulatorial ao paciente com disfunção decorrente de alterações do sistema músculo-esquelético', 'physiotherapy', '22', NULL, '202609', true),
    ('50000195', 'Atendimento fisioterapêutico ambulatorial ao paciente com disfunção decorrente de queimaduras', 'physiotherapy', '22', NULL, '202609', true),
    ('50000209', 'Atendimento fisioterapêutico ambulatorial ao paciente com disfunção decorrente de alterações do sistema linfático e/ou vascular periférico', 'physiotherapy', '22', NULL, '202609', true),
    ('50000217', 'Atendimento fisioterapêutico ambulatorial no pré e pós cirúrgico e em recuperação de tecidos', 'physiotherapy', '22', NULL, '202609', true),
    ('50000233', 'Atendimento fisioterapêutico ambulatorial para alterações inflamatórias e ou degenerativas do aparelho genito-urinário e reprodutor, e/ou proctológico', 'physiotherapy', '22', NULL, '202609', true),
    ('50000241', 'Consulta domiciliar em fisioterapia', 'physiotherapy', '22', NULL, '202609', true),
    ('50000250', 'Atendimento fisioterapêutico domiciliar ao paciente com disfunção decorrente de lesão do sistema nervoso central e/ou periférico', 'physiotherapy', '22', NULL, '202609', true),
    ('50000268', 'Atendimento fisioterapêutico domiciliar ao paciente com disfunção decorrente de alterações do sistema músculo-esquelético', 'physiotherapy', '22', NULL, '202609', true),
    ('50000276', 'Atendimento fisioterapêutico domiciliar ao paciente com disfunção decorrente de alterações no sistema respiratório', 'physiotherapy', '22', NULL, '202609', true),
    ('50000284', 'Atendimento fisioterapêutico domiciliar ao paciente com disfunção decorrente de alterações do sistema cardiovascular', 'physiotherapy', '22', NULL, '202609', true),
    ('50000292', 'Atendimento fisioterapêutico domiciliar ao paciente com disfunção decorrente de queimaduras', 'physiotherapy', '22', NULL, '202609', true),
    ('50000306', 'Atendimento fisioterapêutico domiciliar ao paciente com disfunção decorrente de alterações do sistema linfático e/ou vascular periférico', 'physiotherapy', '22', NULL, '202609', true),
    ('50000314', 'Atendimento fisioterapêutico domiciliar no pré e pós cirúrgico e em recuperação de tecidos', 'physiotherapy', '22', NULL, '202609', true),
    ('50000322', 'Atendimento fisioterapêutico domiciliar por alterações endocrino-metabólicas', 'physiotherapy', '22', NULL, '202609', true),
    ('50000330', 'Atendimento fisioterapêutico domiciliar para alterações inflamatórias e ou degenerativas do aparelho genito-urinário, reprodutor e/ou proctológico', 'physiotherapy', '22', NULL, '202609', true),
    ('50000470', 'Sessão de psicoterapia individual por psicólogo', 'psychology', '22', NULL, '202609', true),
    ('50000489', 'Sessão de psicoterapia em grupo por psicólogo', 'psychology', '22', NULL, '202609', true),
    ('50000497', 'Sessão de psicoterapia em casal por psicólogo', 'psychology', '22', NULL, '202609', true),
    ('50000500', 'Sessão de psicoterapia familiar por psicólogo', 'psychology', '22', NULL, '202609', true),
    ('50000713', 'Atendimento fisioterapêutico ambulatorial ao paciente independente ou com dependência parcial, com disfunção decorrente de lesão do sistema nervoso central e/ou periférico', 'physiotherapy', '22', NULL, '202609', true),
    ('50000730', 'Atendimento fisioterapêutico ambulatorial individual ao paciente com disfunção decorrente de alterações no sistema respiratório', 'physiotherapy', '22', NULL, '202609', true),
    ('50000748', 'Atendimento fisioterapêutico ambulatorial em grupo aos pacientes com disfunção decorrente de alterações no sistema respiratório', 'physiotherapy', '22', NULL, '202609', true),
    ('50000756', 'Atendimento fisioterapêutico ambulatorial individual ao paciente com disfunção decorrente de alterações do sistema cardiovascular', 'physiotherapy', '22', NULL, '202609', true),
    ('50000764', 'Atendimento fisioterapêutico ambulatorial em grupo aos pacientes com disfunção decorrente de alterações do sistema cardiovascular', 'physiotherapy', '22', NULL, '202609', true),
    ('50000772', 'Atendimento fisioterapêutico ambulatorial individual por alterações endocrino-metabólicas', 'physiotherapy', '22', NULL, '202609', true),
    ('50000780', 'Atendimento fisioterapêutico ambulatorial em grupo por alterações endocrino-metabólicas', 'physiotherapy', '22', NULL, '202609', true),
    ('50001078', 'Atendimento fisioterapêutico ambulatorial ao paciente com dependência total com disfunção decorrente de lesão do sistema nervoso central e/ou periférico', 'physiotherapy', '22', NULL, '202609', true),
    ('50001183', 'Sessão em psicologia individual', 'psychology', '22', NULL, '202609', true),
    ('50001191', 'Sessão em psicologia em grupo', 'psychology', '22', NULL, '202609', true),
    ('50001221', 'CONSULTA AMBULATORIAL EM PSICOLOGIA', 'psychology', '22', NULL, '202609', true),
    ('50001248', 'CONSULTA DOMICILIAR EM PSICOLOGIA', 'psychology', '22', NULL, '202609', true)
```
