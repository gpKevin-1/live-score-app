<script setup>
import { ref, computed, onMounted, watch } from 'vue'
import { useRouter } from 'vue-router'
import * as XLSX from 'xlsx'
import ScheduleTimetableModal from '../components/ScheduleTimetableModal.vue'

const router = useRouter()
const hubUrl = import.meta.env.VITE_HUB_URL || 'http://localhost:5190/scoreHub'
const apiBaseUrl = hubUrl.replace(/\/scoreHub\/?$/i, '')

const STORAGE_DRAW_KEY = 'tournament_draw_groups_v1'
const DEFAULT_CATEGORIES = ['男子單打', '女子單打', '男子雙打', '女子雙打', '混合雙打']
const DOUBLES_CATEGORIES = ['男子雙打', '女子雙打', '混合雙打']

const registeredEntries = ref([])
const registrationsRoster = ref([])
const matchHistory = ref([])
const isLoading = ref(false)
const isSavingDraw = ref(false)
const loadError = ref('')

const selectedCategory = ref('男子雙打')
const poolCount = ref(1)
const roundMode = ref('single')
const roundLabel = ref('預賽 / 小組賽')

const poolAdvanceMap = ref({})
const playoffSeedCount = ref(0)
const playoffPlacementMode = ref('random_draw') // 'random_draw' | 'by_rank'
const drawnSeedKeys = ref([])
const drawnSlotOrderKeys = ref([])

const drawConfigsByCategory = ref({})
const statusMessage = ref('')
const isTimetableOpen = ref(false)

// 報名配對與組別管理大型 Modal 狀態
const rosterModalOpen = ref(false)
const unregSectionCollapsed = ref(false)
const rosterManageCollapsed = ref(false)
const modalActiveCategory = ref('男子雙打')
const quickPairTargets = ref({}) // { [entryKey]: partnerEntryKey }
const rosterSearchKeyword = ref('')
const rosterGenderFilter = ref('all') // 'all' | '男' | '女'
const isActionSubmitting = ref(false)
const modalFeedback = ref({ type: '', text: '' })

// 右側「未報名 / 幫選手新增組別」表單狀態
const quickAddForm = ref({
          selectedPlayerKey: '',
          name: '',
          gender: '男',
          skillLevel: 10,
          targetCategories: ['男子雙打'],
          partnerCode: ''
})

const toPositiveIntOrNull = (val) => {
          if (val === undefined || val === null) return null
          const str = String(val).trim()
          if (!/^\d+$/.test(str)) return null
          const num = Number(str)
          return Number.isSafeInteger(num) && num > 0 ? num : null
}

const isSinglesCategory = (cat) => {
          const s = String(cat || '').trim()
          return s === '男子單打' || s === '女子單打' || s.includes('單打')
}

const isCurrentModalSingles = computed(() => {
          return isSinglesCategory(modalActiveCategory.value)
})

const currentConfig = computed(() => {
          return drawConfigsByCategory.value[selectedCategory.value] || null
})

const normalizeGender = (val) => {
          const s = String(val ?? '').trim().toLowerCase()
          if (!s) return ''
          if (s === '女' || s === 'f' || s === 'female' || s === 'woman' || s === 'girl') return '女'
          if (s === '男' || s === 'm' || s === 'male' || s === 'man' || s === 'boy') return '男'
          return String(val).trim()
}

const normalizePlayerNameKey = (name) => String(name || '').trim().toLowerCase()

const fetchRegistrationsRoster = async () => {
          const endpoints = [
            `${apiBaseUrl}/api/registrations`,
            `${apiBaseUrl}/api/matches/registrations`
          ]

          for (const url of endpoints) {
            try {
              const res = await fetch(url)
              if (!res.ok) continue
              const data = await res.json()
              const list = Array.isArray(data)
                ? data
                : (Array.isArray(data?.items) ? data.items : (Array.isArray(data?.data) ? data.data : []))
              if (Array.isArray(list)) {
                registrationsRoster.value = list
                return
              }
            } catch (err) {
              console.warn(`嘗試讀取 ${url} 失敗:`, err)
            }
          }
}

const registrationProfileByName = computed(() => {
          const map = new Map()

          registrationsRoster.value.forEach((row) => {
            const rawName = String(row?.name ?? row?.playerName ?? '').trim()
            if (!rawName) return
            const key = normalizePlayerNameKey(rawName)

            const rawGender = normalizeGender(row?.gender ?? row?.sex)
            const rawLevel = row?.skillLevel ?? row?.skill_level ?? row?.level
            const parsedLevel = rawLevel !== undefined && rawLevel !== null && String(rawLevel).trim() !== ''
              ? Number(rawLevel)
              : null
            const code = String(row?.pairingCode ?? row?.pairing_code ?? row?.partnerCode ?? '').trim()

            const prev = map.get(key)
            const categoriesSet = new Set(prev?.categories || [])

            if (Array.isArray(row?.entries)) {
              row.entries.forEach((en) => {
                const cat = String(en?.eventCategory ?? en?.event_category ?? '').trim()
                if (cat) categoriesSet.add(cat)
              })
            }

            map.set(key, {
              id: toPositiveIntOrNull(row?.id) ?? prev?.id ?? null,
              name: rawName,
              gender: rawGender || prev?.gender || '',
              skillLevel: Number.isFinite(parsedLevel) && parsedLevel > 0 ? parsedLevel : (prev?.skillLevel ?? null),
              pairingCode: code || prev?.pairingCode || '',
              categories: categoriesSet
            })
          })

          return map
})

const fetchMatchHistory = async () => {
          try {
            const res = await fetch(`${apiBaseUrl}/api/matches/history`)
            if (!res.ok) throw new Error(`HTTP ${res.status}`)
            const data = await res.json()
            matchHistory.value = Array.isArray(data) ? data : []
          } catch (err) {
            console.warn('載入歷史完賽紀錄失敗:', err)
          }
}

const normalizeTeamKey = (name) => String(name || '').trim().toLowerCase()

const isKnockoutRoundLabel = (roundText) => {
          const r = String(roundText || '')
          return r.includes('複賽') || r.includes('決賽') || r.includes('準決賽')
}

const findStageRecordForMatch = (matchItem, stageMode = 'auto') => {
          const a = normalizeTeamKey(matchItem?.teamA)
          const b = normalizeTeamKey(matchItem?.teamB)
          const cat = normalizeTeamKey(matchItem?.eventCategory || selectedCategory.value)

          const stageCandidates = (matchHistory.value || []).filter((rec) => {
            const recIsKnockout = isKnockoutRoundLabel(rec?.round)
            if (stageMode === 'prelim' && recIsKnockout) return false
            if (stageMode === 'playoff' && !recIsKnockout) return false

            const recCat = normalizeTeamKey(rec?.eventCategory)
            return !cat || !recCat || cat === recCat
          })

          if (stageCandidates.length === 0) return null

          const sortedStageCandidates = [...stageCandidates].sort(
            (x, y) => Number(y.recordId || 0) - Number(x.recordId || 0)
          )

          if (a && b) {
            const targetPair = [a, b].sort().join('__vs__')
            const exactPairMatch = sortedStageCandidates.find((rec) => {
              const recA = normalizeTeamKey(rec?.teamA)
              const recB = normalizeTeamKey(rec?.teamB)
              if (!recA || !recB) return false
              return [recA, recB].sort().join('__vs__') === targetPair
            })
            if (exactPairMatch) return exactPairMatch
          }

          if (stageMode === 'playoff' && Number(matchItem?.playoffNumber || 1) === 1) {
            const isPlaceholderA = !a || a.includes('組第') || a.includes('勝方') || a.includes('種子')
            const isPlaceholderB = !b || b.includes('組第') || b.includes('勝方') || b.includes('種子')
            if (isPlaceholderA && isPlaceholderB) {
              return sortedStageCandidates[0] || null
            }
          }

          return null
}

const formatPointsOnly = (record, compact = false) => {
          if (!record) return ''
          const pA = Number(record.scoreA ?? 0)
          const pB = Number(record.scoreB ?? 0)
          return compact ? `${pA}:${pB}` : `${pA} : ${pB}`
}

const poolStandingsById = computed(() => {
          const cfg = currentConfig.value
          const map = {}
          if (!cfg || !Array.isArray(cfg.pools)) return map

          const allMatches = Array.isArray(cfg.matches) ? cfg.matches : []

          cfg.pools.forEach((pool, idx) => {
            const poolId = pool.poolId || `pool_${idx + 1}`
            const poolName = pool.poolName || getPoolLabel(idx)
            const teams = Array.isArray(pool.teams) ? pool.teams : []

            const stats = new Map()
            teams.forEach((t) => {
              const name = String(t.displayTeamName || '').trim()
              if (!name) return
              stats.set(normalizeTeamKey(name), {
                teamName: name,
                wins: 0,
                played: 0,
                pointsFor: 0,
                pointsAgainst: 0
              })
            })

            const poolMatches = allMatches.filter(m => m.poolId === poolId || m.poolName === poolName)
            poolMatches.forEach((m) => {
              const rec = findStageRecordForMatch(m, 'prelim')
              if (!rec) return
              const keyA = normalizeTeamKey(rec.teamA || m.teamA)
              const keyB = normalizeTeamKey(rec.teamB || m.teamB)
              const scoreA = Number(rec.scoreA ?? 0)
              const scoreB = Number(rec.scoreB ?? 0)

              if (stats.has(keyA)) {
                const sA = stats.get(keyA)
                sA.played += 1
                sA.pointsFor += scoreA
                sA.pointsAgainst += scoreB
                if (normalizeTeamKey(rec.winner) === keyA || scoreA > scoreB) {
                  sA.wins += 1
                }
              }
              if (stats.has(keyB)) {
                const sB = stats.get(keyB)
                sB.played += 1
                sB.pointsFor += scoreB
                sB.pointsAgainst += scoreA
                if (normalizeTeamKey(rec.winner) === keyB || scoreB > scoreA) {
                  sB.wins += 1
                }
              }
            })

            const ranked = Array.from(stats.values()).sort((x, y) => {
              if (y.wins !== x.wins) return y.wins - x.wins
              const diffX = x.pointsFor - x.pointsAgainst
              const diffY = y.pointsFor - y.pointsAgainst
              if (diffY !== diffX) return diffY - diffX
              return y.pointsFor - x.pointsFor
            })

            map[poolId] = {
              poolId,
              poolName,
              rankedTeams: ranked
            }
          })

          return map
})

const resolveActualTeamNameForSlot = (slot) => {
          if (!slot) return ''
          const standing = poolStandingsById.value[slot.poolId]
          const rankIdx = Math.max(0, (Number(slot.rank) || 1) - 1)
          const rankedEntry = standing?.rankedTeams?.[rankIdx]
          if (rankedEntry && rankedEntry.played > 0) {
            return rankedEntry.teamName
          }
          return slot.label
}

const findEdgeScoreLabel = (poolId, poolName, teamA, teamB) => {
          const cfg = currentConfig.value
          const matches = Array.isArray(cfg?.matches) ? cfg.matches : []
          const matched = matches.find(m =>
            (m.poolId === poolId || m.poolName === poolName) &&
            (
              (normalizeTeamKey(m.teamA) === normalizeTeamKey(teamA) && normalizeTeamKey(m.teamB) === normalizeTeamKey(teamB)) ||
              (normalizeTeamKey(m.teamA) === normalizeTeamKey(teamB) && normalizeTeamKey(m.teamB) === normalizeTeamKey(teamA))
            )
          )
          const rec = findStageRecordForMatch(
            matched || { teamA, teamB, eventCategory: selectedCategory.value },
            'prelim'
          )
          return rec ? formatPointsOnly(rec, true) : ''
}

const saveLocalConfigs = (configsMap) => {
          try {
            localStorage.setItem(STORAGE_DRAW_KEY, JSON.stringify(configsMap))
          } catch (err) {
            console.warn('寫入本機抽籤設定失敗:', err)
          }
}

const loadSavedConfigs = () => {
          try {
            const raw = localStorage.getItem(STORAGE_DRAW_KEY)
            if (raw) {
              const parsed = JSON.parse(raw)
              if (parsed && typeof parsed === 'object') {
                drawConfigsByCategory.value = parsed
              }
            }
          } catch (err) {
            console.warn('讀取本機抽籤設定失敗:', err)
          }
}

const getPoolLabel = (index) => {
          const letters = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ'
          const code = letters[index] || `${index + 1}`
          return `${code} 組`
}

const getPoolShortCode = (poolName, index) => {
          const raw = String(poolName || '').replace(/\s*組$/, '').trim()
          if (raw) return raw
          const letters = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ'
          return letters[index] || `${index + 1}`
}

const ensurePoolAdvanceDefaults = (count, existingMap = {}) => {
          const next = {}
          const n = Math.max(1, Number(count) || 1)
          for (let i = 1; i <= n; i++) {
            const pid = `pool_${i}`
            const defaultAdv = n === 1 ? 3 : 1
            next[pid] = Math.max(0, Number(existingMap[pid] ?? defaultAdv) || 0)
          }
          return next
}

watch(poolCount, (newVal) => {
          poolAdvanceMap.value = ensurePoolAdvanceDefaults(newVal, poolAdvanceMap.value)
})

const categories = computed(() => {
          const fromEntries = registeredEntries.value
            .map(e => (e.eventCategory || '').trim())
            .filter(Boolean)
          const fromRoster = Array.from(registrationProfileByName.value.values())
            .flatMap(p => Array.from(p.categories || []))
          const fromSaved = Object.keys(drawConfigsByCategory.value || {})
          return Array.from(new Set([...DEFAULT_CATEGORIES, ...fromEntries, ...fromRoster, ...fromSaved]))
})

const entriesInCategory = computed(() => {
          return registeredEntries.value.filter(e => e.eventCategory === selectedCategory.value)
})

const getEntryKey = (entry, idx = 0) => {
          return String(entry?.entryId ?? `${entry?.eventCategory || ''}__${entry?.displayTeamName || ''}__${idx}`)
}

const isEntryUnpaired = (entry) => {
          if (!entry) return false
          if (isSinglesCategory(entry.eventCategory)) return false
          if (entry.isPaired === false || entry.hasPartner === false || entry.unpaired === true) {
            return true
          }
          const cat = String(entry.eventCategory || '')
          const isDoubles = DOUBLES_CATEGORIES.includes(cat) || cat.includes('雙打')
          if (!isDoubles) return false

          if (entry.partnerName || entry.partnerCode || entry.partnerEntryId) {
            return false
          }
          const teamName = String(entry.displayTeamName || '').trim()
          if (!teamName || teamName.includes('待配對')) return true
          return !/[/／+&、]/.test(teamName)
}

const getPairingStatusTone = (entry) => {
          if (isSinglesCategory(entry?.eventCategory)) {
            return { code: 'singles', label: '單打已報名' }
          }
          if (!isEntryUnpaired(entry)) {
            return { code: 'paired', label: '已配對' }
          }
          const hasCode = Boolean(String(entry?.pairingCode || entry?.partnerCode || '').trim())
          return hasCode
            ? { code: 'pending_code', label: '有配對碼·待配' }
            : { code: 'unpaired', label: '未配對' }
}

const modalEntriesInCategory = computed(() => {
          return registeredEntries.value.filter(e => e.eventCategory === modalActiveCategory.value)
})

const modalPairedEntries = computed(() => {
          if (isCurrentModalSingles.value) return []
          return modalEntriesInCategory.value.filter(e => !isEntryUnpaired(e))
})

const modalUnpairedEntries = computed(() => {
          if (isCurrentModalSingles.value) return []
          return modalEntriesInCategory.value.filter(e => isEntryUnpaired(e))
})

const resolveEntryGender = (entry) => {
          const direct = normalizeGender(entry?.gender)
          if (direct === '男' || direct === '女') return direct
          const cleanName = String(entry?.displayTeamName || '').replace(/（[^）]*）|\([^)]*\)/g, '').trim()
          const prof = registrationProfileByName.value.get(normalizePlayerNameKey(cleanName))
          return normalizeGender(prof?.gender)
}

const getPartnerCandidatesFor = (srcEntry, srcKey) => {
          const cat = String(modalActiveCategory.value || '')
          const srcGender = resolveEntryGender(srcEntry)

          return modalUnpairedEntries.value.filter((cand, cIdx) => {
            const origIdx = modalUnpairedEntries.value.indexOf(cand)
            const candKey = getEntryKey(cand, origIdx >= 0 ? origIdx : cIdx)
            if (candKey === srcKey) return false

            const candGender = resolveEntryGender(cand)
            if (cat.includes('男子雙打') || cat.includes('男雙')) {
              if (srcGender === '男' && candGender && candGender !== '男') return false
              if (candGender && candGender !== '男') return false
            } else if (cat.includes('女子雙打') || cat.includes('女雙')) {
              if (srcGender === '女' && candGender && candGender !== '女') return false
              if (candGender && candGender !== '女') return false
            } else if (cat.includes('混合雙打') || cat.includes('混雙')) {
              if (srcGender === '男' && candGender === '男') return false
              if (srcGender === '女' && candGender === '女') return false
            }

            return true
          })
}

const extractPlayerNamesFromEntry = (item) => {
          const candidates = []

          if (Array.isArray(item?.players)) {
            item.players.forEach(p => {
              if (typeof p === 'string') candidates.push(p)
              else if (p?.name) candidates.push(p.name)
            })
          }
          if (item?.playerName) candidates.push(String(item.playerName))
          if (item?.partnerName) candidates.push(String(item.partnerName))
          if (item?.displayTeamName) {
            const withoutNote = String(item.displayTeamName).replace(/（[^）]*）|\([^)]*\)/g, '')
            withoutNote.split(/[/／+&、,，]/).forEach(part => candidates.push(part))
          }

          return Array.from(
            new Set(
              candidates
                .map(n => String(n || '').trim())
                .filter(n => n && !n.includes('待配對') && !n.includes('配對碼'))
            )
          )
}

const allPlayersSummary = computed(() => {
          const map = new Map()

          registrationProfileByName.value.forEach((profile, key) => {
            map.set(key, {
              key,
              registrationId: profile.id ?? null,
              name: profile.name,
              gender: profile.gender || '未標示',
              skillLevel: profile.skillLevel ?? '未標示',
              pairingCode: profile.pairingCode || '',
              registeredCategories: new Set(profile.categories || []),
              sampleEntryId: profile.id ?? key
            })
          })

          registeredEntries.value.forEach((item, idx) => {
            const names = extractPlayerNamesFromEntry(item)
            const entryGender = normalizeGender(item?.gender)
            const entryLevelNum = Number(item?.skillLevel)
            const hasValidEntryLevel = Number.isFinite(entryLevelNum) && entryLevelNum > 0

            names.forEach((rawName, pIdx) => {
              const key = normalizePlayerNameKey(rawName)
              if (!key) return

              if (!map.has(key)) {
                map.set(key, {
                  key,
                  registrationId: toPositiveIntOrNull(item?.registrationId),
                  name: rawName,
                  gender: entryGender || '未標示',
                  skillLevel: hasValidEntryLevel ? entryLevelNum : '未標示',
                  pairingCode: String(item?.pairingCode ?? item?.partnerCode ?? '').trim(),
                  registeredCategories: new Set(),
                  sampleEntryId: `${item.entryId ?? idx}_${pIdx}`
                })
              } else {
                const current = map.get(key)
                if (current.gender === '未標示' && entryGender) {
                  current.gender = entryGender
                }
                if (current.skillLevel === '未標示' && hasValidEntryLevel) {
                  current.skillLevel = entryLevelNum
                }
              }

              if (item.eventCategory) {
                map.get(key).registeredCategories.add(item.eventCategory)
              }
            })
          })

          return Array.from(map.values()).map(p => ({
            ...p,
            categoriesList: Array.from(p.registeredCategories)
          }))
})

const malePlayersCount = computed(() => {
          return allPlayersSummary.value.filter(p => normalizeGender(p.gender) === '男').length
})

const femalePlayersCount = computed(() => {
          return allPlayersSummary.value.filter(p => normalizeGender(p.gender) === '女').length
})

const filteredAllPlayersSummary = computed(() => {
          const kw = String(rosterSearchKeyword.value || '').trim().toLowerCase()
          const gFilter = rosterGenderFilter.value

          return allPlayersSummary.value.filter(p => {
            if (gFilter === '男' || gFilter === '女') {
              if (normalizeGender(p.gender) !== gFilter) return false
            }
            if (!kw) return true
            return (
              String(p.name || '').toLowerCase().includes(kw) ||
              String(p.pairingCode || '').toLowerCase().includes(kw) ||
              p.categoriesList.some(c => c.toLowerCase().includes(kw))
            )
          })
})

const unregisteredForModalCategory = computed(() => {
          return allPlayersSummary.value.filter(
            p => !p.registeredCategories.has(modalActiveCategory.value)
          )
})

const unpairedCountInSelectedCategory = computed(() => {
          if (isSinglesCategory(selectedCategory.value)) return 0
          return entriesInCategory.value.filter(e => isEntryUnpaired(e)).length
})

const sanitizeSheetName = (rawName, fallback = 'Sheet') => {
          const cleaned = String(rawName || fallback)
            .replace(/[\\/?*[\]:]/g, '_')
            .trim()
          return (cleaned || fallback).slice(0, 31)
}

const exportRegistrationsExcel = () => {
          modalFeedback.value = { type: '', text: '' }

          const allPlayers = allPlayersSummary.value
          if (allPlayers.length === 0 && registeredEntries.value.length === 0) {
            modalFeedback.value = { type: 'error', text: '目前沒有可匯出的報名名單資料。' }
            return
          }

          try {
            const wb = XLSX.utils.book_new()

            const genderRank = (g) => {
              const norm = normalizeGender(g)
              if (norm === '男') return 1
              if (norm === '女') return 2
              return 3
            }

            const sortedPlayers = [...allPlayers].sort((a, b) => {
              const rankDiff = genderRank(a.gender) - genderRank(b.gender)
              if (rankDiff !== 0) return rankDiff
              return 0
            })

            const totalRows = sortedPlayers.map((pl, idx) => {
              const g = normalizeGender(pl.gender)
              return {
                '編號': idx + 1,
                '選手姓名': pl.name,
                '性別': g || '未標示',
                '羽球級數': pl.skillLevel !== '未標示' ? pl.skillLevel : '',
                '報名組別數': pl.categoriesList.length,
                '參加組別': pl.categoriesList.length > 0 ? pl.categoriesList.join('、') : '尚無組別'
              }
            })

            totalRows.push({})
            totalRows.push({
              '編號': '統計',
              '選手姓名': `總報名人數：${sortedPlayers.length} 人`,
              '性別': `男 ${malePlayersCount.value} / 女 ${femalePlayersCount.value}`,
              '羽球級數': '',
              '報名組別數': '',
              '參加組別': ''
            })

            const summarySheet = XLSX.utils.json_to_sheet(totalRows)
            summarySheet['!cols'] = [
              { wch: 9 },
              { wch: 17 },
              { wch: 20 },
              { wch: 13 },
              { wch: 13 },
              { wch: 37 }
            ]
            XLSX.utils.book_append_sheet(wb, summarySheet, sanitizeSheetName('報名人員總表'))

            const usedSheetNames = new Set([sanitizeSheetName('報名人員總表')])

            categories.value.forEach((cat) => {
              const catEntries = registeredEntries.value.filter(e => (e.eventCategory || '').trim() === cat)
              const isSingle = isSinglesCategory(cat)

              const catRows = catEntries.length > 0
                ? catEntries.map((item, idx) => {
                    const statusInfo = getPairingStatusTone(item)
                    const g = resolveEntryGender(item)
                    const baseRow = {
                      '序號': idx + 1,
                      '組別': cat,
                      '參賽名稱 / 組合': item.displayTeamName || ''
                    }
                    if (isSingle) {
                      baseRow['性別'] = g || '未標示'
                    }
                    baseRow['配對狀態'] = statusInfo.label
                    baseRow['級數'] = item.skillLevel || ''
                    return baseRow
                  })
                : (() => {
                    const emptyRow = {
                      '序號': '-',
                      '組別': cat,
                      '參賽名稱 / 組合': '目前尚無報名資料'
                    }
                    if (isSingle) {
                      emptyRow['性別'] = ''
                    }
                    emptyRow['配對狀態'] = ''
                    emptyRow['級數'] = ''
                    return [emptyRow]
                  })()

              const catSheet = XLSX.utils.json_to_sheet(catRows)
              catSheet['!cols'] = isSingle
                ? [
                    { wch: 8 },
                    { wch: 14 },
                    { wch: 24 },
                    { wch: 10 },
                    { wch: 14 },
                    { wch: 10 }
                  ]
                : [
                    { wch: 8 },
                    { wch: 14 },
                    { wch: 28 },
                    { wch: 14 },
                    { wch: 10 }
                  ]

              let baseSheetName = sanitizeSheetName(cat, '組別')
              let uniqueSheetName = baseSheetName
              let suffix = 2
              while (usedSheetNames.has(uniqueSheetName)) {
                uniqueSheetName = sanitizeSheetName(`${baseSheetName}_${suffix}`, '組別')
                suffix++
              }
              usedSheetNames.add(uniqueSheetName)
              XLSX.utils.book_append_sheet(wb, catSheet, uniqueSheetName)
            })

            const now = new Date()
            const dateStamp = [
              now.getFullYear(),
              String(now.getMonth() + 1).padStart(2, '0'),
              String(now.getDate()).padStart(2, '0')
            ].join('')

            const fileName = `報名總名單_${dateStamp}.xlsx`
            XLSX.writeFile(wb, fileName)

            modalFeedback.value = {
              type: 'success',
              text: `已匯出「${fileName}」（含報名人員總表【男女排序】及 ${categories.value.length} 個組別分頁）。`
            }
            statusMessage.value = `📊 已匯出 Excel 總名單：${fileName}`
          } catch (err) {
            console.error('匯出 Excel 失敗:', err)
            modalFeedback.value = {
              type: 'error',
              text: `匯出 Excel 失敗：${err?.message || '請確認是否已安裝 xlsx 套件'}`
            }
          }
}

const openRosterModal = (prefillCategory = null) => {
          const targetCat = prefillCategory || selectedCategory.value || '男子雙打'
          modalActiveCategory.value = targetCat
          unregSectionCollapsed.value = false
          rosterManageCollapsed.value = false
          quickPairTargets.value = {}
          rosterSearchKeyword.value = ''
          rosterGenderFilter.value = 'all'
          modalFeedback.value = { type: '', text: '' }
          quickAddForm.value = {
            selectedPlayerKey: '',
            name: '',
            gender: targetCat.includes('女') ? '女' : '男',
            skillLevel: 10,
            targetCategories: [targetCat],
            partnerCode: ''
          }
          rosterModalOpen.value = true
}

const closeRosterModal = () => {
          rosterModalOpen.value = false
          modalFeedback.value = { type: '', text: '' }
}

watch(modalActiveCategory, (cat) => {
          quickPairTargets.value = {}
          modalFeedback.value = { type: '', text: '' }
          if (cat && !quickAddForm.value.targetCategories.includes(cat)) {
            quickAddForm.value.targetCategories = [cat]
          }
          if (!quickAddForm.value.selectedPlayerKey && !quickAddForm.value.name) {
            if (cat.includes('女')) {
              quickAddForm.value.gender = '女'
            } else if (cat.includes('男')) {
              quickAddForm.value.gender = '男'
            }
          }
})

const pairWithSelectedPartner = async (srcEntry, srcIdx) => {
          modalFeedback.value = { type: '', text: '' }
          const srcKey = getEntryKey(srcEntry, srcIdx)
          const chosenPartnerKey = quickPairTargets.value[srcKey] || ''

          const candidates = getPartnerCandidatesFor(srcEntry, srcKey)
          const targetEntry = candidates.find((e, cIdx) => {
            const origIdx = modalUnpairedEntries.value.indexOf(e)
            const k = getEntryKey(e, origIdx >= 0 ? origIdx : cIdx)
            return k === chosenPartnerKey
          })

          if (!targetEntry) {
            modalFeedback.value = { type: 'error', text: '請先從下拉選單選擇要配對的對象。' }
            return
          }

          isActionSubmitting.value = true
          try {
            const cleanSrcName = String(srcEntry.displayTeamName || '').replace(/（[^）]*）|\([^)]*\)/g, '').trim()
            const cleanTargetName = String(targetEntry.displayTeamName || '').replace(/（[^）]*）|\([^)]*\)/g, '').trim()
            const pairedName = `${cleanSrcName} / ${cleanTargetName}`
            const mergedCode = String(srcEntry.pairingCode || srcEntry.partnerCode || targetEntry.pairingCode || targetEntry.partnerCode || '').trim()
            const srcId = toPositiveIntOrNull(srcEntry.entryId)
            const targetId = toPositiveIntOrNull(targetEntry.entryId)

            const res = await fetch(`${apiBaseUrl}/api/registrations/pair`, {
              method: 'POST',
              headers: { 'Content-Type': 'application/json' },
              body: JSON.stringify({
                eventCategory: modalActiveCategory.value,
                entryId: srcId,
                partnerEntryId: targetId,
                partnerCode: mergedCode || null,
                teamAName: cleanSrcName,
                teamBName: cleanTargetName,
                pairedDisplayTeamName: pairedName
              })
            })

            if (res.ok) {
              await Promise.all([fetchRegisteredEntries(), fetchRegistrationsRoster()])
              const nextTargets = { ...quickPairTargets.value }
              delete nextTargets[srcKey]
              delete nextTargets[chosenPartnerKey]
              quickPairTargets.value = nextTargets
              modalFeedback.value = { type: 'success', text: `已完成配對：${pairedName}` }
              statusMessage.value = `🤝 已更新「${modalActiveCategory.value}」配對：${pairedName}`
              return
            }

            if (res.status === 404 || res.status === 405) {
              registeredEntries.value = registeredEntries.value
                .filter(item => item !== targetEntry)
                .map(item => item === srcEntry
                  ? {
                      ...item,
                      displayTeamName: pairedName,
                      partnerName: cleanTargetName,
                      pairingCode: mergedCode || item.pairingCode,
                      isPaired: true
                    }
                  : item
                )
              const nextTargets = { ...quickPairTargets.value }
              delete nextTargets[srcKey]
              delete nextTargets[chosenPartnerKey]
              quickPairTargets.value = nextTargets
              modalFeedback.value = { type: 'success', text: `已於目前名單完成配對：${pairedName}` }
              statusMessage.value = `🤝 已於目前名單更新配對：${pairedName}`
              return
            }

            const msg = await res.text()
            throw new Error(msg || `HTTP ${res.status}`)
          } catch (err) {
            modalFeedback.value = { type: 'error', text: `配對失敗：${err.message || '請稍後再試'}` }
          } finally {
            isActionSubmitting.value = false
          }
}

const unpairTeamEntry = async (entry, idx) => {
          modalFeedback.value = { type: '', text: '' }
          const label = entry?.displayTeamName || '此組合'
          const cat = entry?.eventCategory || modalActiveCategory.value

          if (!confirm(`確定要解除「${cat}」中「${label}」的配對嗎？雙方會回到未配對狀態。`)) {
            return
          }

          isActionSubmitting.value = true
          try {
            const validEntryId = toPositiveIntOrNull(entry?.entryId)
            const res = await fetch(`${apiBaseUrl}/api/registrations/unpair`, {
              method: 'POST',
              headers: { 'Content-Type': 'application/json' },
              body: JSON.stringify({
                entryId: validEntryId,
                eventCategory: cat
              })
            })

            if (res.ok) {
              await Promise.all([fetchRegisteredEntries(), fetchRegistrationsRoster()])
              modalFeedback.value = { type: 'success', text: `已解除配對：${label}` }
              statusMessage.value = `↩️ 已解除「${cat}」配對：${label}`
              return
            }

            if (res.status === 404 || res.status === 405) {
              const names = extractPlayerNamesFromEntry(entry)
              const firstName = names[0] || label
              const secondName = names[1] || ''
              const withoutTarget = registeredEntries.value.filter(item => item !== entry)
              const restored = [
                {
                  ...entry,
                  displayTeamName: firstName,
                  playerName: firstName,
                  partnerName: '',
                  matchedPartnerName: '',
                  isPaired: false
                }
              ]
              if (secondName) {
                restored.push({
                  ...entry,
                  entryId: validEntryId ? `${validEntryId}_b` : undefined,
                  displayTeamName: secondName,
                  playerName: secondName,
                  partnerName: '',
                  matchedPartnerName: '',
                  isPaired: false
                })
              }
              registeredEntries.value = [...withoutTarget, ...restored]
              modalFeedback.value = { type: 'success', text: `已於目前畫面拆組：${label}` }
              return
            }

            const msg = await res.text()
            throw new Error(msg || `HTTP ${res.status}`)
          } catch (err) {
            modalFeedback.value = { type: 'error', text: `拆組失敗：${err.message || '請稍後再試'}` }
          } finally {
            isActionSubmitting.value = false
          }
}

const deleteTeamOrEntry = async (entry, idx) => {
          modalFeedback.value = { type: '', text: '' }
          const label = entry?.displayTeamName || '此筆報名'
          const cat = entry?.eventCategory || modalActiveCategory.value
          const singlesMode = isSinglesCategory(cat)
          const actionLabel = singlesMode ? '刪除' : '刪組合'

          const confirmText = singlesMode
            ? `確定要刪除「${cat}」中的「${label}」嗎？此動作會移除該選手在此單打組別的報名資料。`
            : `確定要刪除「${cat}」中的「${label}」嗎？此動作會移除該筆組別報名資料。`

          if (!confirm(confirmText)) {
            return
          }

          isActionSubmitting.value = true
          try {
            const entryId = toPositiveIntOrNull(entry?.entryId)
            const regId = toPositiveIntOrNull(entry?.registrationId)
            const candidateRequests = []

            if (entryId !== null) {
              candidateRequests.push({
                url: `${apiBaseUrl}/api/registrations/entries/${entryId}`,
                options: { method: 'DELETE' }
              })
              candidateRequests.push({
                url: `${apiBaseUrl}/api/matches/registrations/${entryId}`,
                options: { method: 'DELETE' }
              })
            }

            candidateRequests.push({
              url: `${apiBaseUrl}/api/registrations/entries`,
              options: {
                method: 'DELETE',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({
                  entryId,
                  registrationId: regId,
                  eventCategory: cat,
                  displayTeamName: label
                })
              }
            })

            let deletedOnBackend = false
            let lastErrorText = ''

            for (const reqCfg of candidateRequests) {
              try {
                const res = await fetch(reqCfg.url, reqCfg.options)
                if (res.ok) {
                  deletedOnBackend = true
                  break
                }
                if (res.status !== 404 && res.status !== 405) {
                  lastErrorText = await res.text()
                  break
                }
              } catch (err) {
                console.warn(`嘗試刪除端點 ${reqCfg.url} 失敗:`, err)
              }
            }

            if (deletedOnBackend) {
              await Promise.all([fetchRegisteredEntries(), fetchRegistrationsRoster()])
              const key = getEntryKey(entry, idx)
              const nextTargets = { ...quickPairTargets.value }
              delete nextTargets[key]
              quickPairTargets.value = nextTargets
              modalFeedback.value = { type: 'success', text: `已${actionLabel}：${label}（${cat}）` }
              statusMessage.value = `🗑️ 已${actionLabel}「${cat}」：${label}`
              return
            }

            if (lastErrorText) {
              throw new Error(lastErrorText)
            }

            registeredEntries.value = registeredEntries.value.filter(item => item !== entry)
            const key = getEntryKey(entry, idx)
            const nextTargets = { ...quickPairTargets.value }
            delete nextTargets[key]
            quickPairTargets.value = nextTargets
            modalFeedback.value = {
              type: 'success',
              text: `已從目前畫面移除「${label}」`
            }
            statusMessage.value = `🗑️ 已從目前畫面移除「${label}」`
          } catch (err) {
            modalFeedback.value = { type: 'error', text: `刪除失敗：${err.message || '請稍後再試'}` }
          } finally {
            isActionSubmitting.value = false
          }
}

const deletePlayerFromRoster = async (player) => {
          modalFeedback.value = { type: '', text: '' }
          const pName = player?.name || '此選手'

          if (!confirm(`確定要從人員名單刪除「${pName}」嗎？這會連同該選手的所有報名組別與配對一併移除。`)) {
            return
          }

          isActionSubmitting.value = true
          try {
            const regId = toPositiveIntOrNull(player?.registrationId)
            const candidateRequests = []

            if (regId !== null) {
              candidateRequests.push({
                url: `${apiBaseUrl}/api/registrations/${regId}`,
                options: { method: 'DELETE' }
              })
            }

            candidateRequests.push({
              url: `${apiBaseUrl}/api/registrations`,
              options: {
                method: 'DELETE',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({
                  id: regId,
                  name: pName
                })
              }
            })

            let deletedOnBackend = false
            let lastErrorText = ''

            for (const reqCfg of candidateRequests) {
              try {
                const res = await fetch(reqCfg.url, reqCfg.options)
                if (res.ok) {
                  deletedOnBackend = true
                  break
                }
                if (res.status !== 404 && res.status !== 405) {
                  lastErrorText = await res.text()
                  break
                }
              } catch (err) {
                console.warn(`嘗試刪除人員端點 ${reqCfg.url} 失敗:`, err)
              }
            }

            if (deletedOnBackend) {
              await Promise.all([fetchRegisteredEntries(), fetchRegistrationsRoster()])
              if (normalizePlayerNameKey(quickAddForm.value.name) === normalizePlayerNameKey(pName)) {
                quickAddForm.value.selectedPlayerKey = ''
                quickAddForm.value.name = ''
              }
              modalFeedback.value = { type: 'success', text: `已從人員名單刪除「${pName}」` }
              statusMessage.value = `🗑️ 已刪除人員名單：「${pName}」`
              return
            }

            if (lastErrorText) {
              throw new Error(lastErrorText)
            }

            registrationsRoster.value = registrationsRoster.value.filter(
              row => normalizePlayerNameKey(row?.name ?? row?.playerName) !== normalizePlayerNameKey(pName)
            )
            registeredEntries.value = registeredEntries.value.filter(
              entry => !extractPlayerNamesFromEntry(entry).some(
                n => normalizePlayerNameKey(n) === normalizePlayerNameKey(pName)
              )
            )
            modalFeedback.value = { type: 'success', text: `已從目前人員名單移除「${pName}」` }
            statusMessage.value = `🗑️ 已從目前人員名單移除「${pName}」`
          } catch (err) {
            modalFeedback.value = { type: 'error', text: `刪除人員失敗：${err.message || '請稍後再試'}` }
          } finally {
            isActionSubmitting.value = false
          }
}

const pickUnregisteredPlayer = (player) => {
          quickAddForm.value.selectedPlayerKey = player.key
          quickAddForm.value.name = player.name
          quickAddForm.value.gender = (player.gender === '男' || player.gender === '女') ? player.gender : '男'
          quickAddForm.value.skillLevel = Number.isFinite(Number(player.skillLevel)) && Number(player.skillLevel) > 0
            ? Number(player.skillLevel)
            : 10
          if (!quickAddForm.value.targetCategories.includes(modalActiveCategory.value)) {
            quickAddForm.value.targetCategories = [modalActiveCategory.value]
          }
          modalFeedback.value = { type: '', text: '' }
}

const submitQuickAddCategories = async () => {
          modalFeedback.value = { type: '', text: '' }
          const cleanName = String(quickAddForm.value.name || '').trim()
          const level = Number(quickAddForm.value.skillLevel)
          const cats = Array.isArray(quickAddForm.value.targetCategories)
            ? quickAddForm.value.targetCategories.filter(Boolean)
            : []

          if (!cleanName) {
            modalFeedback.value = { type: 'error', text: '請輸入或選擇選手姓名。' }
            return
          }
          if (!Number.isInteger(level) || level <= 0) {
            modalFeedback.value = { type: 'error', text: '級數請輸入正整數。' }
            return
          }
          if (cats.length === 0) {
            modalFeedback.value = { type: 'error', text: '請至少勾選一個想新增參加的組別。' }
            return
          }

          isActionSubmitting.value = true
          try {
            const cleanCode = String(quickAddForm.value.partnerCode || '').trim().toUpperCase()
            const entries = cats.map(catName => ({
              eventCategory: catName,
              partnerCodeInput: DOUBLES_CATEGORIES.includes(catName) && cleanCode ? cleanCode : null
            }))

            const res = await fetch(`${apiBaseUrl}/api/registrations`, {
              method: 'POST',
              headers: { 'Content-Type': 'application/json' },
              body: JSON.stringify({
                name: cleanName,
                gender: quickAddForm.value.gender,
                skillLevel: String(level),
                entries
              })
            })

            const data = await res.json().catch(() => ({}))
            if (!res.ok) {
              throw new Error(data.message || `HTTP ${res.status}`)
            }

            await Promise.all([fetchRegisteredEntries(), fetchRegistrationsRoster()])
            quickAddForm.value.partnerCode = ''
            quickAddForm.value.selectedPlayerKey = ''
            modalFeedback.value = {
              type: 'success',
              text: `已幫「${cleanName}」新增組別：${cats.join('、')}`
            }
            statusMessage.value = `➕ 已幫「${cleanName}」新增報名組別：${cats.join('、')}`
          } catch (err) {
            modalFeedback.value = { type: 'error', text: `新增失敗：${err.message || '請稍後再試'}` }
          } finally {
            isActionSubmitting.value = false
          }
}

const previewPools = computed(() => {
          const count = Math.max(1, Math.min(Number(poolCount.value) || 1, Math.max(1, entriesInCategory.value.length)))
          const cfgPools = currentConfig.value?.pools
          if (Array.isArray(cfgPools) && cfgPools.length === count) {
            return cfgPools.map((p, idx) => ({
              poolId: p.poolId || `pool_${idx + 1}`,
              poolName: p.poolName || getPoolLabel(idx),
              teamCount: Array.isArray(p.teams) ? p.teams.length : 0
            }))
          }

          const totalTeams = entriesInCategory.value.length
          return Array.from({ length: count }, (_, idx) => {
            const teamCount = totalTeams > 0
              ? Math.floor(totalTeams / count) + (idx < (totalTeams % count) ? 1 : 0)
              : 0
            return {
              poolId: `pool_${idx + 1}`,
              poolName: getPoolLabel(idx),
              teamCount
            }
          })
})

const shuffleArray = (list) => {
          const arr = [...list]
          for (let i = arr.length - 1; i > 0; i--) {
            const j = Math.floor(Math.random() * (i + 1))
            ;[arr[i], arr[j]] = [arr[j], arr[i]]
          }
          return arr
}

const qualifierSlotOptions = computed(() => {
          const activeAdvanceMap = currentConfig.value?.playoffConfig?.poolAdvanceMap || poolAdvanceMap.value || {}
          const rawPools = Array.isArray(currentConfig.value?.pools) && currentConfig.value.pools.length > 0
            ? currentConfig.value.pools
            : previewPools.value

          const maxRank = Math.max(
            1,
            ...rawPools.map(p => Math.max(0, Number(activeAdvanceMap[p.poolId] ?? 1) || 0))
          )

          const list = []
          for (let rank = 1; rank <= maxRank; rank++) {
            rawPools.forEach((p, idx) => {
              const pid = p.poolId || `pool_${idx + 1}`
              const pname = p.poolName || getPoolLabel(idx)
              const limit = Math.max(0, Number(activeAdvanceMap[pid] ?? 1) || 0)
              if (rank <= limit) {
                list.push({
                  key: `${pid}_rank_${rank}`,
                  label: `${pname}第${rank}名`,
                  poolId: pid,
                  poolName: pname,
                  rank
                })
              }
            })
          }
          return list
})

const totalAdvancingFromPools = computed(() => {
          return qualifierSlotOptions.value.length
})

const maxSelectableSeeds = computed(() => {
          return Math.max(0, totalAdvancingFromPools.value - 2)
})

const buildStaggeredRankOrder = (optionsList) => {
          if (!Array.isArray(optionsList) || optionsList.length <= 1) {
            return [...(optionsList || [])]
          }

          const byRank = new Map()
          for (const item of optionsList) {
            const r = Number(item.rank) || 1
            if (!byRank.has(r)) byRank.set(r, [])
            byRank.get(r).push(item)
          }

          const ranks = Array.from(byRank.keys()).sort((a, b) => a - b)
          const firstPlacePool = [...(byRank.get(1) || [])]
          const secondPlacePool = [...(byRank.get(2) || [])]
          const otherPlacePool = ranks
            .filter(r => r > 2)
            .flatMap(r => byRank.get(r) || [])

          // 第 2 名錯開組別順序（例如 2 組時先 B2 再 A2）
          const orderedSeconds = []
          if (secondPlacePool.length === 1) {
            orderedSeconds.push(secondPlacePool[0])
          } else if (secondPlacePool.length === 2) {
            orderedSeconds.push(secondPlacePool[1], secondPlacePool[0])
          } else if (secondPlacePool.length > 2) {
            const shift = 1
            for (let i = 0; i < secondPlacePool.length; i++) {
              orderedSeconds.push(secondPlacePool[(i + shift) % secondPlacePool.length])
            }
          }

          // 嚴格交替放入第 1 名與第 2 名，盡量避免同組也避免同排名相鄰
          const result = []
          const queue1 = [...firstPlacePool]
          const queue2 = [...orderedSeconds]

          const takeNextFromQueue = (queue, prevItem) => {
            if (queue.length === 0) return null
            if (!prevItem) return queue.shift()

            // 優先挑不同組別（poolId !== prevItem.poolId）
            const diffPoolIdx = queue.findIndex(cand => cand.poolId !== prevItem.poolId)
            if (diffPoolIdx >= 0) {
              return queue.splice(diffPoolIdx, 1)[0]
            }
            return queue.shift()
          }

          let turn = queue1.length >= queue2.length ? 1 : 2

          while (queue1.length > 0 || queue2.length > 0) {
            const prev = result[result.length - 1] || null

            if (turn === 1 && queue1.length > 0) {
              result.push(takeNextFromQueue(queue1, prev))
              turn = queue2.length > 0 ? 2 : 1
            } else if (turn === 2 && queue2.length > 0) {
              result.push(takeNextFromQueue(queue2, prev))
              turn = queue1.length > 0 ? 1 : 2
            } else if (queue1.length > 0) {
              result.push(takeNextFromQueue(queue1, prev))
            } else if (queue2.length > 0) {
              result.push(takeNextFromQueue(queue2, prev))
            }
          }

          // 附加其他名次（第 3 名以後）
          for (const extra of otherPlacePool) {
            result.push(extra)
          }

          // 最終保護：若相鄰兩項 rank 相同，嘗試與後方第一個不同 rank 的項目交換
          for (let i = 0; i < result.length - 1; i++) {
            if (Number(result[i].rank) === Number(result[i + 1].rank)) {
              const swapIdx = result.findIndex(
                (cand, idx) => idx > i + 1 && Number(cand.rank) !== Number(result[i].rank)
              )
              if (swapIdx > i + 1) {
                ;[result[i + 1], result[swapIdx]] = [result[swapIdx], result[i + 1]]
              }
            }
          }

          return result
}

const resolveSeedAndChallengerSlots = (
          optionsList,
          seedCountVal,
          savedSeedKeys = [],
          savedChallengerOrderKeys = [],
          mode = playoffPlacementMode.value
) => {
          const safeMaxSeeds = Math.max(0, optionsList.length - 2)
          const safeSeedCount = Math.max(0, Math.min(safeMaxSeeds, Number(seedCountVal) || 0))
          const allKeys = optionsList.map(o => o.key)
          const optionByKey = new Map(optionsList.map(o => [o.key, o]))

          let chosenSeedKeys = []
          if (safeSeedCount > 0) {
            if (mode === 'random_draw') {
              const validSaved = savedSeedKeys.filter(k => optionByKey.has(k))
              if (validSaved.length >= safeSeedCount) {
                chosenSeedKeys = validSaved.slice(0, safeSeedCount)
              } else {
                const remainingPool = shuffleArray(allKeys.filter(k => !validSaved.includes(k)))
                chosenSeedKeys = [...validSaved, ...remainingPool.slice(0, safeSeedCount - validSaved.length)]
              }
            } else {
              const staggeredAll = buildStaggeredRankOrder(optionsList)
              chosenSeedKeys = staggeredAll.slice(0, safeSeedCount).map(o => o.key)
            }
          }

          const seedSet = new Set(chosenSeedKeys)
          const seedSlots = chosenSeedKeys.map((k, idx) => ({
            ...optionByKey.get(k),
            isSeed: true,
            seedNumber: idx + 1,
            branchIndex: idx + 1,
            branchName: `★ 種子 ${idx + 1}`,
            label: optionByKey.get(k).label
          }))

          const remainingOptions = optionsList.filter(o => !seedSet.has(o.key))
          let orderedChallengers = []

          if (mode === 'random_draw') {
            const remByKey = new Map(remainingOptions.map(o => [o.key, o]))
            for (const k of savedChallengerOrderKeys) {
              if (remByKey.has(k)) {
                orderedChallengers.push(remByKey.get(k))
                remByKey.delete(k)
              }
            }
            if (remByKey.size > 0) {
              orderedChallengers.push(...shuffleArray(Array.from(remByKey.values())))
            }
          } else {
            orderedChallengers = buildStaggeredRankOrder(remainingOptions)
          }

          const challengerBranchIndex = seedSlots.length + 1
          const challengerSlots = orderedChallengers.map((item) => ({
            ...item,
            isSeed: false,
            seedNumber: null,
            branchIndex: challengerBranchIndex,
            branchName: '晉級籤位',
            label: item.label
          }))

          return {
            chosenSeedKeys,
            orderedChallengerKeys: challengerSlots.map(c => c.key),
            seedSlots,
            challengerSlots,
            branchCount: Math.max(1, seedSlots.length + (challengerSlots.length > 0 ? 1 : 0))
          }
}

watch([qualifierSlotOptions, playoffSeedCount, playoffPlacementMode], ([options, sCount, mode]) => {
          if (mode === 'random_draw') {
            const resolved = resolveSeedAndChallengerSlots(
              options,
              sCount,
              drawnSeedKeys.value,
              drawnSlotOrderKeys.value,
              'random_draw'
            )
            drawnSeedKeys.value = resolved.chosenSeedKeys
            drawnSlotOrderKeys.value = resolved.orderedChallengerKeys
          }
}, { immediate: true })

const buildPlayoffConfigPayload = (
          seedKeysVal = drawnSeedKeys.value,
          challengerKeysVal = drawnSlotOrderKeys.value
) => {
          const seeds = Math.max(0, Math.min(maxSelectableSeeds.value, Number(playoffSeedCount.value) || 0))
          const resolved = resolveSeedAndChallengerSlots(
            qualifierSlotOptions.value,
            seeds,
            seedKeysVal,
            challengerKeysVal,
            playoffPlacementMode.value
          )
          return {
            branchCount: resolved.branchCount,
            seedCount: seeds,
            drawnSeedKeys: resolved.chosenSeedKeys,
            placementMode: playoffPlacementMode.value,
            drawnSlotOrderKeys: resolved.orderedChallengerKeys,
            poolAdvanceMap: { ...poolAdvanceMap.value }
          }
}

const syncFormWithCategory = (cat) => {
          const cfg = drawConfigsByCategory.value[cat]
          if (cfg) {
            const pCount = cfg.poolCount || 1
            poolCount.value = pCount
            roundMode.value = cfg.roundMode || 'single'
            roundLabel.value = cfg.roundLabel || '預賽 / 小組賽'
            const savedAdvance = cfg.playoffConfig?.poolAdvanceMap || {}
            poolAdvanceMap.value = ensurePoolAdvanceDefaults(pCount, savedAdvance)
            playoffSeedCount.value = Math.max(0, Number(cfg.playoffConfig?.seedCount ?? 0) || 0)
            playoffPlacementMode.value = cfg.playoffConfig?.placementMode || 'random_draw'
            drawnSeedKeys.value = Array.isArray(cfg.playoffConfig?.drawnSeedKeys)
              ? [...cfg.playoffConfig.drawnSeedKeys]
              : []
            drawnSlotOrderKeys.value = Array.isArray(cfg.playoffConfig?.drawnSlotOrderKeys)
              ? [...cfg.playoffConfig.drawnSlotOrderKeys]
              : []
          } else {
            poolAdvanceMap.value = ensurePoolAdvanceDefaults(poolCount.value, poolAdvanceMap.value)
          }
}

const setAllPoolsAdvanceTo = (n) => {
          const safe = Math.max(0, Number(n) || 0)
          const next = {}
          for (const p of previewPools.value) {
            next[p.poolId] = safe
          }
          poolAdvanceMap.value = { ...poolAdvanceMap.value, ...next }
}

const buildPolygonCycleGeometry = (teamNames, poolId = '', poolName = '') => {
          const n = teamNames.length
          const cx = 180
          const cy = 140
          const r = 68

          if (n <= 0) return { nodes: [], edges: [], cx, cy }

          if (n === 1) {
            return {
              cx,
              cy,
              nodes: [{
                index: 0,
                name: teamNames[0],
                x: cx,
                y: cy - r,
                labelX: cx,
                labelY: cy - r - 18,
                anchor: 'middle'
              }],
              edges: []
            }
          }

          if (n === 2) {
            const p1 = { x: cx - 68, y: cy }
            const p2 = { x: cx + 68, y: cy }
            const midX = (p1.x + p2.x) / 2
            const midY = (p1.y + p2.y) / 2 - 12
            return {
              cx,
              cy,
              nodes: [
                { index: 0, name: teamNames[0], x: p1.x, y: p1.y, labelX: p1.x, labelY: p1.y - 20, anchor: 'middle' },
                { index: 1, name: teamNames[1], x: p2.x, y: p2.y, labelX: p2.x, labelY: p2.y + 24, anchor: 'middle' }
              ],
              edges: [{
                from: 0,
                to: 1,
                x1: p1.x,
                y1: p1.y,
                x2: p2.x,
                y2: p2.y,
                midX,
                midY,
                scoreLabel: findEdgeScoreLabel(poolId, poolName, teamNames[0], teamNames[1])
              }]
            }
          }

          const nodes = teamNames.map((name, idx) => {
            const angle = -Math.PI / 2 + (2 * Math.PI * idx) / n
            const x = cx + r * Math.cos(angle)
            const y = cy + r * Math.sin(angle)
            const cosA = Math.cos(angle)
            const sinA = Math.sin(angle)

            let anchor = 'middle'
            if (cosA > 0.25) anchor = 'start'
            else if (cosA < -0.25) anchor = 'end'

            const offsetX = cosA * 12
            const offsetY = sinA < -0.7 ? -15 : (sinA > 0.7 ? 18 : 4)

            return {
              index: idx,
              name,
              x,
              y,
              labelX: x + offsetX,
              labelY: y + offsetY,
              anchor
            }
          })

          const edges = []
          for (let i = 0; i < n; i++) {
            for (let j = i + 1; j < n; j++) {
              const x1 = nodes[i].x
              const y1 = nodes[i].y
              const x2 = nodes[j].x
              const y2 = nodes[j].y
              const rawMidX = (x1 + x2) / 2
              const rawMidY = (y1 + y2) / 2
              const dx = rawMidX - cx
              const dy = rawMidY - cy
              const dist = Math.hypot(dx, dy) || 1
              const pushOut = dist < 18 ? 16 : 6
              const midX = rawMidX + (dx / dist) * pushOut
              const midY = rawMidY + (dy / dist) * pushOut

              edges.push({
                from: i,
                to: j,
                x1,
                y1,
                x2,
                y2,
                midX,
                midY,
                scoreLabel: findEdgeScoreLabel(poolId, poolName, teamNames[i], teamNames[j])
              })
            }
          }

          return { cx, cy, nodes, edges }
}

const prelimDiagramPools = computed(() => {
          const cfg = currentConfig.value
          if (!cfg || !Array.isArray(cfg.pools)) return []

          const allMatches = Array.isArray(cfg.matches) ? cfg.matches : []
          return cfg.pools.map((pool, idx) => {
            const poolId = pool.poolId || `pool_${idx + 1}`
            const poolName = pool.poolName || getPoolLabel(idx)
            const shortCode = getPoolShortCode(poolName, idx)
            const teams = Array.isArray(pool.teams) ? pool.teams : []
            const teamNames = teams.map(t => t.displayTeamName)
            const poolMatches = allMatches.filter(m => m.poolId === poolId || m.poolName === poolName)
            const geometry = buildPolygonCycleGeometry(teamNames, poolId, poolName)

            return {
              poolId,
              poolName,
              shortCode,
              advanceCount: cfg.playoffConfig?.poolAdvanceMap?.[poolId] ?? poolAdvanceMap.value[poolId] ?? 1,
              teamNames,
              poolMatches,
              geometry
            }
          })
})

const buildPlayoffBracketAndMatches = (
          category,
          optionsList,
          seedCountVal,
          savedSeedKeys = [],
          savedChallengerKeys = [],
          mode = playoffPlacementMode.value,
          existingPlayoffMatches = []
) => {
          const resolved = resolveSeedAndChallengerSlots(
            optionsList,
            seedCountVal,
            savedSeedKeys,
            savedChallengerKeys,
            mode
          )

          const matches = []
          let playoffNo = 1
          const stamp = Date.now()

          const findSavedPlayoffRecord = (playoffNumber, teamA, teamB) => {
            const matchedConfigRow = Array.isArray(existingPlayoffMatches)
              ? existingPlayoffMatches.find(row => Number(row.playoffNumber) === Number(playoffNumber))
              : null
            const targetA = matchedConfigRow?.teamA || teamA
            const targetB = matchedConfigRow?.teamB || teamB
            return findStageRecordForMatch(
              { teamA: targetA, teamB: targetB, playoffNumber, eventCategory: category },
              'playoff'
            )
          }

          const orderedLeafSlots = mode === 'by_rank'
            ? buildStaggeredRankOrder(optionsList)
            : [...resolved.seedSlots, ...resolved.challengerSlots]

          const slotRowHeight = 72
          const topPad = 24
          const bottomPad = 24
          const slotBoxWidth = 186
          const slotBoxHeight = 48
          const matchBoxWidth = 186
          const matchBoxHeight = 74

          const placedSlots = orderedLeafSlots.map((item, idx) => {
            const isSeedItem = resolved.seedSlots.some(s => s.key === item.key)
            const actualName = resolveActualTeamNameForSlot(item)
            const label = actualName && actualName !== item.label
              ? `${actualName}（${item.label}）`
              : item.label
            const centerY = topPad + idx * slotRowHeight + slotBoxHeight / 2

            return {
              id: `leaf_${item.key}_${idx}`,
              slotLabel: item.label,
              actualTeamName: actualName,
              label,
              branchName: isSeedItem ? `★ 種子 ${idx + 1}` : '晉級籤位',
              branchIndex: idx + 1,
              isSeed: isSeedItem,
              x: 16,
              y: centerY,
              width: slotBoxWidth,
              height: slotBoxHeight
            }
          })

          const matchCards = []
          const connectors = []
          let activeNodes = placedSlots.map(n => ({ ...n }))
          let roundIdx = 1
          let colIndex = 1

          while (activeNodes.length >= 2) {
            const nextRoundNodes = []
            const isFinalRound = activeNodes.length === 2
            const colX = 16 + slotBoxWidth + (colIndex - 1) * 236 + 48

            for (let i = 0; i + 1 < activeNodes.length; i += 2) {
              const matchNumber = playoffNo++
              const playoffCode = `複賽${matchNumber}`
              const nodeA = activeNodes[i]
              const nodeB = activeNodes[i + 1]
              const stageDesc = isFinalRound
                ? '冠軍決賽'
                : (activeNodes.length === 4 ? '準決賽' : `第${roundIdx}輪`)

              const teamAName = nodeA.actualTeamName || nodeA.label
              const teamBName = nodeB.actualTeamName || nodeB.label

              matches.push({
                drawMatchId: `${category}_po_${stamp}_${matchNumber}`,
                playoffNumber: matchNumber,
                poolId: isFinalRound ? 'playoff_final' : `playoff_r${roundIdx}`,
                poolName: playoffCode,
                eventCategory: category,
                stageType: 'playoff',
                playoffRoundNumber: roundIdx,
                stageCode: 'PLAYOFF',
                roundCode: roundIdx,
                bracketCode: isFinalRound ? 'FINAL' : `ROUND_${roundIdx}`,
                round: `${playoffCode} · ${stageDesc}`,
                teamA: teamAName,
                teamB: teamBName,
                teamAEntryId: null,
                teamBEntryId: null
              })

              const rec = findSavedPlayoffRecord(matchNumber, teamAName, teamBName)
              const displayA = rec?.teamA || teamAName
              const displayB = rec?.teamB || teamBName
              const centerY = (nodeA.y + nodeB.y) / 2

              const card = {
                id: `m_${matchNumber}`,
                matchNumber,
                label: playoffCode,
                matchupText: `${displayA} vs ${displayB}`,
                subLabel: rec ? `分數 ${formatPointsOnly(rec, true)} · 勝:${rec.winner}` : stageDesc,
                scoreLabel: rec ? formatPointsOnly(rec, true) : '',
                winnerLabel: rec?.winner || '',
                isFinal: isFinalRound,
                x: colX,
                y: centerY,
                width: matchBoxWidth,
                height: matchBoxHeight
              }
              matchCards.push(card)

              connectors.push({
                id: `conn_${matchNumber}`,
                type: 'bracket_pair',
                fromTop: { x: nodeA.x + nodeA.width, y: nodeA.y },
                fromBottom: { x: nodeB.x + nodeB.width, y: nodeB.y },
                toBox: { x: card.x, y: card.y }
              })

              const winnerName = rec?.winner || `${playoffCode}勝方`
              nextRoundNodes.push({
                id: `win_${matchNumber}`,
                slotLabel: winnerName,
                actualTeamName: rec?.winner || '',
                label: winnerName,
                branchIndex: nodeA.branchIndex,
                isSeed: false,
                x: card.x,
                y: card.y,
                width: card.width,
                height: card.height
              })
            }

            if (activeNodes.length % 2 === 1) {
              nextRoundNodes.push(activeNodes[activeNodes.length - 1])
            }

            activeNodes = nextRoundNodes
            roundIdx++
            colIndex++
          }

          const finalCard = matchCards.length > 0 ? matchCards[matchCards.length - 1] : null
          const crownBoxWidth = 108
          const crownBoxHeight = 68
          const crownX = finalCard ? finalCard.x + finalCard.width + 44 : 16 + slotBoxWidth + 60
          const crownY = finalCard ? finalCard.y : (topPad + bottomPad) / 2

          if (finalCard) {
            connectors.push({
              id: 'conn_crown',
              type: 'crown_line',
              fromX: finalCard.x + finalCard.width,
              fromY: finalCard.y,
              toX: crownX,
              toY: crownY
            })
          }

          const svgHeight = Math.max(
            180,
            topPad + Math.max(1, placedSlots.length) * slotRowHeight + bottomPad,
            crownY + crownBoxHeight / 2 + 24
          )
          const svgWidth = Math.max(700, crownX + crownBoxWidth + 28)

          const seedSummary = resolved.seedSlots.length > 0
            ? resolved.seedSlots.map(s => `${s.label}（種子）`).join('、')
            : '無'

          return {
            matches,
            resolved,
            tree: {
              branchCount: resolved.branchCount,
              seedCount: resolved.seedSlots.length,
              seedSummary,
              placementModeLabel: mode === 'random_draw'
                ? '抽籤決定種子與位置'
                : '各組第1名錯開 · 對別組第2名',
              slotCount: placedSlots.length,
              svgWidth,
              svgHeight,
              placedSlots,
              matchCards,
              connectors,
              crownBox: {
                x: crownX,
                y: crownY,
                width: crownBoxWidth,
                height: crownBoxHeight,
                championName: finalCard?.winnerLabel || '冠軍'
              }
            }
          }
}

const buildPairBracketPath = (conn) => {
          const startXTop = conn.fromTop.x
          const startYTop = conn.fromTop.y
          const startXBot = conn.fromBottom.x
          const startYBot = conn.fromBottom.y
          const endX = conn.toBox.x
          const endY = conn.toBox.y

          const maxStartX = Math.max(startXTop, startXBot)
          const spineX = Math.min(endX - 14, maxStartX + 22)

          return [
            `M ${startXTop} ${startYTop}`,
            `L ${spineX} ${startYTop}`,
            `L ${spineX} ${startYBot}`,
            `L ${startXBot} ${startYBot}`,
            `M ${spineX} ${endY}`,
            `L ${endX} ${endY}`
          ].join(' ')
}

const playoffTournamentTree = computed(() => {
          const cfg = currentConfig.value
          const seedCount = Math.max(0, Number(cfg?.playoffConfig?.seedCount ?? playoffSeedCount.value) || 0)
          const activeMode = cfg?.playoffConfig?.placementMode || playoffPlacementMode.value
          const activeSeedKeys = Array.isArray(cfg?.playoffConfig?.drawnSeedKeys) && cfg.playoffConfig.drawnSeedKeys.length > 0
            ? cfg.playoffConfig.drawnSeedKeys
            : drawnSeedKeys.value
          const activeChallengerKeys = Array.isArray(cfg?.playoffConfig?.drawnSlotOrderKeys) && cfg.playoffConfig.drawnSlotOrderKeys.length > 0
            ? cfg.playoffConfig.drawnSlotOrderKeys
            : drawnSlotOrderKeys.value

          return buildPlayoffBracketAndMatches(
            selectedCategory.value,
            qualifierSlotOptions.value,
            seedCount,
            activeSeedKeys,
            activeChallengerKeys,
            activeMode,
            cfg?.playoffMatches || []
          ).tree
})

const fetchRegisteredEntries = async () => {
          isLoading.value = true
          loadError.value = ''
          try {
            const res = await fetch(`${apiBaseUrl}/api/matches/registered-entries`)
            if (!res.ok) throw new Error(`HTTP ${res.status}`)
            const data = await res.json()
            registeredEntries.value = Array.isArray(data) ? data : []

            if (entriesInCategory.value.length === 0 && registeredEntries.value.length > 0) {
              const firstCat = registeredEntries.value[0].eventCategory
              if (firstCat) {
                selectedCategory.value = firstCat
                syncFormWithCategory(firstCat)
              }
            }
          } catch (err) {
            console.error('撈取已報名名單失敗:', err)
            loadError.value = '無法載入已報名名單，請確認後端 API（/api/matches/registered-entries）是否已啟動。'
          } finally {
            isLoading.value = false
          }
}

const fetchDrawConfigsFromDb = async () => {
          try {
            const res = await fetch(`${apiBaseUrl}/api/matches/draw-configs`)
            if (!res.ok) throw new Error(`HTTP ${res.status}`)
            const dbMap = await res.json()
            if (dbMap && typeof dbMap === 'object' && Object.keys(dbMap).length > 0) {
              const merged = {}
              const allKeys = new Set([
                ...Object.keys(drawConfigsByCategory.value || {}),
                ...Object.keys(dbMap)
              ])
              for (const key of allKeys) {
                const localCfg = drawConfigsByCategory.value?.[key] || {}
                const remoteCfg = dbMap[key] || {}
                merged[key] = {
                  ...localCfg,
                  ...remoteCfg,
                  matches: Array.isArray(remoteCfg.matches) && remoteCfg.matches.length > 0
                    ? remoteCfg.matches
                    : (localCfg.matches || []),
                  playoffMatches: Array.isArray(remoteCfg.playoffMatches) && remoteCfg.playoffMatches.length > 0
                    ? remoteCfg.playoffMatches
                    : (localCfg.playoffMatches || []),
                  playoffConfig: remoteCfg.playoffConfig || localCfg.playoffConfig || null
                }
              }
              drawConfigsByCategory.value = merged
              saveLocalConfigs(merged)
              syncFormWithCategory(selectedCategory.value)
            }
          } catch (err) {
            console.warn('從後端同步抽籤設定失敗，沿用本機快取:', err)
          }
}

const persistCategoryDrawToDb = async (categoryConfig) => {
          isSavingDraw.value = true
          try {
            const res = await fetch(`${apiBaseUrl}/api/matches/draw-configs`, {
              method: 'POST',
              headers: { 'Content-Type': 'application/json' },
              body: JSON.stringify({
                eventCategory: categoryConfig.eventCategory,
                poolCount: categoryConfig.poolCount,
                roundMode: categoryConfig.roundMode,
                roundLabel: categoryConfig.roundLabel,
                isPlayoff: false,
                playoffConfig: categoryConfig.playoffConfig || null,
                pools: categoryConfig.pools || [],
                matches: categoryConfig.matches || []
              })
            })
            if (!res.ok) {
              const errBody = await res.text()
              throw new Error(errBody || `HTTP ${res.status}`)
            }
            const result = await res.json()

            if (Array.isArray(categoryConfig.playoffMatches) && categoryConfig.playoffMatches.length > 0) {
              const playoffRes = await fetch(`${apiBaseUrl}/api/matches/draw-configs`, {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({
                  eventCategory: categoryConfig.eventCategory,
                  poolCount: categoryConfig.poolCount,
                  roundMode: categoryConfig.roundMode,
                  roundLabel: '複賽',
                  isPlayoff: true,
                  playoffConfig: categoryConfig.playoffConfig || null,
                  pools: [],
                  matches: categoryConfig.playoffMatches
                })
              })
              if (!playoffRes.ok) {
                const errBody = await playoffRes.text()
                throw new Error(errBody || `複賽儲存失敗 HTTP ${playoffRes.status}`)
              }
            }

            return { ok: true, updatedAt: result.updatedAt || categoryConfig.updatedAt }
          } catch (err) {
            console.error('儲存抽籤設定到資料庫失敗:', err)
            return { ok: false, error: err.message }
          } finally {
            isSavingDraw.value = false
          }
}

const persistOnlyPrelimToDb = async (categoryConfig) => {
          isSavingDraw.value = true
          try {
            const res = await fetch(`${apiBaseUrl}/api/matches/draw-configs`, {
              method: 'POST',
              headers: { 'Content-Type': 'application/json' },
              body: JSON.stringify({
                eventCategory: categoryConfig.eventCategory,
                poolCount: categoryConfig.poolCount,
                roundMode: categoryConfig.roundMode,
                roundLabel: categoryConfig.roundLabel,
                isPlayoff: false,
                playoffConfig: categoryConfig.playoffConfig || null,
                pools: categoryConfig.pools || [],
                matches: categoryConfig.matches || []
              })
            })
            if (!res.ok) {
              const errBody = await res.text()
              throw new Error(errBody || `HTTP ${res.status}`)
            }
            const result = await res.json()
            return { ok: true, updatedAt: result.updatedAt || categoryConfig.updatedAt }
          } catch (err) {
            console.error('儲存預賽抽籤設定到資料庫失敗:', err)
            return { ok: false, error: err.message }
          } finally {
            isSavingDraw.value = false
          }
}

const persistOnlyPlayoffToDb = async (categoryName, playoffMatches, categoryConfig) => {
          isSavingDraw.value = true
          try {
            const res = await fetch(`${apiBaseUrl}/api/matches/draw-configs`, {
              method: 'POST',
              headers: { 'Content-Type': 'application/json' },
              body: JSON.stringify({
                eventCategory: categoryName,
                poolCount: categoryConfig?.poolCount || poolCount.value || 1,
                roundMode: categoryConfig?.roundMode || roundMode.value || 'single',
                roundLabel: '複賽',
                isPlayoff: true,
                playoffConfig: categoryConfig?.playoffConfig || null,
                pools: [],
                matches: playoffMatches
              })
            })
            if (!res.ok) {
              const errBody = await res.text()
              throw new Error(errBody || `HTTP ${res.status}`)
            }
            return { ok: true }
          } catch (err) {
            console.error('儲存複賽對戰到資料庫失敗:', err)
            return { ok: false, error: err.message }
          } finally {
            isSavingDraw.value = false
          }
}

const deleteCategoryDrawFromDb = async (categoryName) => {
          try {
            const encodedCat = encodeURIComponent(categoryName)
            const res = await fetch(`${apiBaseUrl}/api/matches/draw-configs?eventCategory=${encodedCat}`, {
              method: 'DELETE'
            })
            if (!res.ok) throw new Error(`HTTP ${res.status}`)
            return true
          } catch (err) {
            console.error('從資料庫刪除抽籤設定失敗:', err)
            return false
          }
}

const buildRoundRobinMatches = (pools, category, roundText, mode) => {
          const matches = []
          let seq = 1

          for (const pool of pools) {
            const poolCode = String(pool.poolId || `pool_${seq}`).trim()
            const bracketCode = poolCode.toUpperCase()
            const teams = pool.teams
            for (let i = 0; i < teams.length; i++) {
              for (let j = i + 1; j < teams.length; j++) {
                matches.push({
                  drawMatchId: `${category}_${poolCode}_m${seq++}`,
                  poolId: poolCode,
                  poolName: pool.poolName,
                  eventCategory: category,
                  stageType: 'prelim',
                  playoffRoundNumber: 0,
                  stageCode: 'PRELIM',
                  roundCode: 0,
                  bracketCode,
                  round: `${pool.poolName} · ${roundText}`,
                  teamA: teams[i].displayTeamName,
                  teamB: teams[j].displayTeamName,
                  teamAEntryId: teams[i].entryId,
                  teamBEntryId: teams[j].entryId,
                  leg: 1
                })
              }
            }

            if (mode === 'double') {
              for (let i = 0; i < teams.length; i++) {
                for (let j = i + 1; j < teams.length; j++) {
                  matches.push({
                    drawMatchId: `${category}_${poolCode}_m${seq++}`,
                    poolId: poolCode,
                    poolName: pool.poolName,
                    eventCategory: category,
                    stageType: 'prelim',
                    playoffRoundNumber: 0,
                    stageCode: 'PRELIM',
                    roundCode: 0,
                    bracketCode,
                    round: `${pool.poolName} · ${roundText}（次循環）`,
                    teamA: teams[j].displayTeamName,
                    teamB: teams[i].displayTeamName,
                    teamAEntryId: teams[j].entryId,
                    teamBEntryId: teams[i].entryId,
                    leg: 2
                  })
                }
              }
            }
          }

          return matches
}

const generateShuffledPools = (teams, count) => {
          const validPoolCount = Math.max(1, Math.min(Number(count) || 1, teams.length))
          const shuffled = shuffleArray(teams)
          const pools = Array.from({ length: validPoolCount }, (_, idx) => ({
            poolId: `pool_${idx + 1}`,
            poolName: getPoolLabel(idx),
            teams: []
          }))

          shuffled.forEach((team, index) => {
            const targetIdx = index % validPoolCount
            pools[targetIdx].teams.push(team)
          })

          return { validPoolCount, pools }
}

const runOnlyPrelimDraw = async () => {
          const cat = selectedCategory.value
          const teams = entriesInCategory.value
          if (teams.length < 2) {
            alert(`「${cat}」目前報名隊伍不足 2 組，無法抽籤產生預賽對戰。`)
            return
          }

          const { validPoolCount, pools } = generateShuffledPools(teams, poolCount.value)
          poolCount.value = validPoolCount
          poolAdvanceMap.value = ensurePoolAdvanceDefaults(validPoolCount, poolAdvanceMap.value)

          const matches = buildRoundRobinMatches(
            pools,
            cat,
            roundLabel.value || '預賽 / 小組賽',
            roundMode.value
          )

          const existing = drawConfigsByCategory.value[cat] || {}
          const safeSeeds = Math.max(0, Math.min(maxSelectableSeeds.value, Number(playoffSeedCount.value) || 0))
          const playoffConfig = buildPlayoffConfigPayload(drawnSeedKeys.value, drawnSlotOrderKeys.value)

          const updatedPlayoffMatches = Array.isArray(existing.playoffMatches) && existing.playoffMatches.length > 0
            ? buildPlayoffBracketAndMatches(
                cat,
                qualifierSlotOptions.value,
                safeSeeds,
                drawnSeedKeys.value,
                drawnSlotOrderKeys.value,
                playoffPlacementMode.value,
                existing.playoffMatches
              ).matches
            : []

          const newConfig = {
            ...existing,
            eventCategory: cat,
            poolCount: validPoolCount,
            roundMode: roundMode.value,
            roundLabel: roundLabel.value || '預賽 / 小組賽',
            pools,
            matches,
            playoffConfig,
            playoffMatches: updatedPlayoffMatches,
            updatedAt: new Date().toLocaleString('zh-TW', { hour12: false })
          }

          drawConfigsByCategory.value = {
            ...drawConfigsByCategory.value,
            [cat]: newConfig
          }
          saveLocalConfigs(drawConfigsByCategory.value)

          const dbRes = await persistOnlyPrelimToDb(newConfig)
          if (dbRes.ok) {
            if (dbRes.updatedAt) {
              drawConfigsByCategory.value[cat].updatedAt = dbRes.updatedAt
              saveLocalConfigs(drawConfigsByCategory.value)
            }
            statusMessage.value = `✅ 已「只抽預賽」完成「${cat}」${validPoolCount} 組抽籤（預賽 ${matches.length} 場）並存入資料庫。`
          } else {
            statusMessage.value = `⚠️ 已「只抽預賽」完成「${cat}」並存於本機，但寫入資料庫失敗：${dbRes.error}`
          }
}

const runPrelimAndPlayoffDraw = async () => {
          const cat = selectedCategory.value
          const teams = entriesInCategory.value
          if (teams.length < 2) {
            alert(`「${cat}」目前報名隊伍不足 2 組，無法抽籤產生對戰。`)
            return
          }

          const { validPoolCount, pools } = generateShuffledPools(teams, poolCount.value)
          poolCount.value = validPoolCount
          poolAdvanceMap.value = ensurePoolAdvanceDefaults(validPoolCount, poolAdvanceMap.value)

          const matches = buildRoundRobinMatches(
            pools,
            cat,
            roundLabel.value || '預賽 / 小組賽',
            roundMode.value
          )

          const safeSeeds = Math.max(0, Math.min(maxSelectableSeeds.value, Number(playoffSeedCount.value) || 0))
          const freshSeedKeys = playoffPlacementMode.value === 'random_draw'
            ? shuffleArray(qualifierSlotOptions.value.map(o => o.key)).slice(0, safeSeeds)
            : []
          const freshChallengerKeys = playoffPlacementMode.value === 'random_draw'
            ? shuffleArray(qualifierSlotOptions.value.map(o => o.key).filter(k => !freshSeedKeys.includes(k)))
            : []

          drawnSeedKeys.value = freshSeedKeys
          drawnSlotOrderKeys.value = freshChallengerKeys

          const playoffConfig = buildPlayoffConfigPayload(freshSeedKeys, freshChallengerKeys)
          const playoffMatches = buildPlayoffBracketAndMatches(
            cat,
            qualifierSlotOptions.value,
            safeSeeds,
            freshSeedKeys,
            freshChallengerKeys,
            playoffPlacementMode.value
          ).matches

          const newConfig = {
            eventCategory: cat,
            poolCount: validPoolCount,
            roundMode: roundMode.value,
            roundLabel: roundLabel.value || '預賽 / 小組賽',
            pools,
            matches,
            playoffConfig,
            playoffMatches,
            updatedAt: new Date().toLocaleString('zh-TW', { hour12: false })
          }

          drawConfigsByCategory.value = {
            ...drawConfigsByCategory.value,
            [cat]: newConfig
          }
          saveLocalConfigs(drawConfigsByCategory.value)

          const dbRes = await persistCategoryDrawToDb(newConfig)
          if (dbRes.ok) {
            if (dbRes.updatedAt) {
              drawConfigsByCategory.value[cat].updatedAt = dbRes.updatedAt
              saveLocalConfigs(drawConfigsByCategory.value)
            }
            statusMessage.value = `✅ 已完成「${cat}」抽預賽＋複賽（${validPoolCount} 組、預賽 ${matches.length} 場、複賽 ${playoffMatches.length} 場）並存入資料庫。`
          } else {
            statusMessage.value = `⚠️ 已完成「${cat}」抽預賽＋複賽並存於本機，但寫入資料庫失敗：${dbRes.error}`
          }
}

const runOnlyPlayoffDraw = async () => {
          const cat = selectedCategory.value
          const existing = drawConfigsByCategory.value[cat] || {
            eventCategory: cat,
            poolCount: poolCount.value || 1,
            roundMode: roundMode.value || 'single',
            roundLabel: roundLabel.value || '預賽 / 小組賽',
            pools: [],
            matches: []
          }

          const safeSeeds = Math.max(0, Math.min(maxSelectableSeeds.value, Number(playoffSeedCount.value) || 0))
          let nextSeedKeys = []
          let nextChallengerKeys = []

          if (playoffPlacementMode.value === 'random_draw') {
            const shuffledAll = shuffleArray(qualifierSlotOptions.value.map(o => o.key))
            nextSeedKeys = shuffledAll.slice(0, safeSeeds)
            nextChallengerKeys = shuffledAll.slice(safeSeeds)
          }

          drawnSeedKeys.value = nextSeedKeys
          drawnSlotOrderKeys.value = nextChallengerKeys

          const playoffConfig = buildPlayoffConfigPayload(nextSeedKeys, nextChallengerKeys)
          const playoffMatches = buildPlayoffBracketAndMatches(
            cat,
            qualifierSlotOptions.value,
            safeSeeds,
            nextSeedKeys,
            nextChallengerKeys,
            playoffPlacementMode.value,
            existing.playoffMatches || []
          ).matches

          const updatedConfig = {
            ...existing,
            playoffConfig,
            playoffMatches,
            updatedAt: new Date().toLocaleString('zh-TW', { hour12: false })
          }

          drawConfigsByCategory.value = {
            ...drawConfigsByCategory.value,
            [cat]: updatedConfig
          }
          saveLocalConfigs(drawConfigsByCategory.value)

          const dbRes = await persistOnlyPlayoffToDb(cat, playoffMatches, updatedConfig)
          if (dbRes.ok) {
            statusMessage.value = `🏆 已「只抽複賽」完成「${cat}」複賽抽籤（共 ${playoffMatches.length} 場），原預賽分組與對戰已保留。`
          } else {
            statusMessage.value = `⚠️ 已「只抽複賽」更新「${cat}」並存於本機，但寫入資料庫失敗：${dbRes.error}`
          }
}

const rebuildMatchesFromCurrentPools = async () => {
          const cfg = drawConfigsByCategory.value[selectedCategory.value]
          if (!cfg || !Array.isArray(cfg.pools)) return

          const matches = buildRoundRobinMatches(
            cfg.pools,
            selectedCategory.value,
            roundLabel.value || '預賽 / 小組賽',
            roundMode.value
          )

          const playoffConfig = buildPlayoffConfigPayload(drawnSeedKeys.value, drawnSlotOrderKeys.value)

          const updatedConfig = {
            ...cfg,
            roundMode: roundMode.value,
            roundLabel: roundLabel.value || '預賽 / 小組賽',
            playoffConfig,
            matches,
            updatedAt: new Date().toLocaleString('zh-TW', { hour12: false })
          }

          drawConfigsByCategory.value = {
            ...drawConfigsByCategory.value,
            [selectedCategory.value]: updatedConfig
          }
          saveLocalConfigs(drawConfigsByCategory.value)

          const dbRes = await persistOnlyPrelimToDb(updatedConfig)
          if (dbRes.ok) {
            statusMessage.value = `🔄 已依目前分組重新產生「${selectedCategory.value}」預賽循環對戰（共 ${matches.length} 場）並已同步至資料庫。`
          } else {
            statusMessage.value = `⚠️ 已重算「${selectedCategory.value}」預賽循環對戰並存於本機，但同步資料庫失敗：${dbRes.error}`
          }
}

const clearCategoryDraw = async () => {
          const targetCat = selectedCategory.value
          if (!confirm(`確定要清除「${targetCat}」的抽籤與分組設定嗎？`)) return

          const next = { ...drawConfigsByCategory.value }
          delete next[targetCat]
          drawConfigsByCategory.value = next
          saveLocalConfigs(next)

          const deletedInDb = await deleteCategoryDrawFromDb(targetCat)
          if (deletedInDb) {
            statusMessage.value = `🗑️ 已清除「${targetCat}」抽籤設定（含資料庫紀錄）。`
          } else {
            statusMessage.value = `⚠️ 已清除本機「${targetCat}」抽籤設定，但刪除資料庫紀錄時發生錯誤。`
          }
}

const handleCategoryChange = (cat) => {
          selectedCategory.value = cat
          statusMessage.value = ''
          syncFormWithCategory(cat)
}

const refreshAllData = async () => {
          await fetchDrawConfigsFromDb()
          await Promise.all([
            fetchRegisteredEntries(),
            fetchRegistrationsRoster(),
            fetchMatchHistory()
          ])
}

const goBackToManager = () => {
          router.push('/manager')
}

onMounted(async () => {
          poolAdvanceMap.value = ensurePoolAdvanceDefaults(poolCount.value)
          loadSavedConfigs()
          syncFormWithCategory(selectedCategory.value)
          await refreshAllData()
})
</script>

<template>
    <div class="draw-page">
        <header class="draw-header">
            <div>
                <h1>🎲 賽程分組、彈性晉級與複賽支線設定</h1>
                <p>可選擇「只抽預賽」、「抽預賽＋複賽」或「只抽複賽」，並支援種子直通與支線淘汰</p>
            </div>
            <div class="header-actions">
                <button @click="isTimetableOpen = true" class="btn-timetable" type="button">
                    📅 產生賽程時間表（含複賽）
                </button>
                <button @click="refreshAllData"
                        :disabled="isLoading || isSavingDraw"
                        class="btn-secondary"
                        type="button">
                    {{ isLoading ? '⏳ 讀取中...' : '🔄 重新載入名單與抽籤' }}
                </button>
                <button @click="goBackToManager" class="btn-primary" type="button">
                    ← 返回管理端（Manager）
                </button>
            </div>
        </header>

        <div v-if="statusMessage" class="status-banner">
            {{ statusMessage }}
        </div>

        <div v-if="loadError" class="error-banner">
            {{ loadError }}
        </div>

        <section class="category-bar">
            <button v-for="cat in categories"
                    :key="cat"
                    type="button"
                    class="cat-pill"
                    :class="{ active: selectedCategory === cat }"
                    @click="handleCategoryChange(cat)">
                <span>{{ cat }}</span>
                <span class="cat-badge">
                    {{ registeredEntries.filter(e => e.eventCategory === cat).length }} 隊
                </span>
                <span v-if="drawConfigsByCategory[cat]" class="drawn-dot" title="已抽籤">✓</span>
            </button>
        </section>

        <div class="draw-grid">
            <section class="panel">
                <div class="panel-top">
                    <h2>1. 「{{ selectedCategory }}」已報名名單（{{ entriesInCategory.length }} 隊）</h2>
                    <button type="button" class="btn-roster-hub" @click="openRosterModal(selectedCategory)">
                        👥 配對與新增組別管理
                    </button>
                </div>

                <div v-if="unpairedCountInSelectedCategory > 0" class="unpaired-notice">
                    有 <strong>{{ unpairedCountInSelectedCategory }}</strong> 筆尚未配對，可按上方「👥 配對與新增組別管理」開啟視窗處理。
                </div>

                <div v-if="entriesInCategory.length === 0" class="empty-box">
                    此組別目前尚無已報名資料。
                </div>
                <div v-else class="entry-list">
                    <div v-for="(item, idx) in entriesInCategory" :key="item.entryId || idx" class="entry-item">
                        <span class="entry-index">#{{ idx + 1 }}</span>
                        <span class="entry-name">{{ item.displayTeamName }}</span>
                        <span v-if="isEntryUnpaired(item)" class="unpaired-tag">待配對</span>
                        <span v-if="item.skillLevel" class="entry-sub">{{ item.skillLevel }}</span>
                    </div>
                </div>

                <hr class="divider" />

                <h2>2. 預賽分組、各組晉級數與複賽抽籤設定</h2>
                <div class="form-grid">
                    <div class="half-split-row full-span">
                        <div class="form-group">
                            <label for="pool-count">預賽分成幾組循環</label>
                            <input id="pool-count"
                                   v-model.number="poolCount"
                                   type="number"
                                   min="1"
                                   :max="Math.max(1, entriesInCategory.length)"
                                   class="input" />
                        </div>

                        <div class="form-group">
                            <label for="round-mode">組內循環方式</label>
                            <select id="round-mode" v-model="roundMode" class="input">
                                <option value="single">單循環（每隊交手 1 次）</option>
                                <option value="double">雙循環（每隊主客交手 2 次）</option>
                            </select>
                        </div>
                    </div>

                    <div class="form-group full-span">
                        <div class="advance-header-row">
                            <label>各組晉級名額（共計 {{ totalAdvancingFromPools }} 個晉級籤位）</label>
                            <div class="quick-set-btns">
                                <button type="button" class="mini-preset" @click="setAllPoolsAdvanceTo(1)">全部取 1</button>
                                <button type="button" class="mini-preset" @click="setAllPoolsAdvanceTo(2)">全部取 2</button>
                                <button type="button" class="mini-preset" @click="setAllPoolsAdvanceTo(3)">全部取 3</button>
                            </div>
                        </div>
                        <div class="pool-advance-grid">
                            <div v-for="p in previewPools" :key="p.poolId" class="pool-advance-item">
                                <span class="pool-adv-name">
                                    {{ p.poolName }}
                                    <small v-if="p.teamCount > 0">（{{ p.teamCount }} 隊循環）</small>
                                </span>
                                <input v-model.number="poolAdvanceMap[p.poolId]"
                                       type="number"
                                       min="0"
                                       :max="Math.max(1, p.teamCount || 8)"
                                       class="input advance-num-input" />
                            </div>
                        </div>
                    </div>

                    <div class="form-group">
                        <label for="playoff-seed-count">從晉級者中抽幾位當種子（直通）</label>
                        <input id="playoff-seed-count"
                               v-model.number="playoffSeedCount"
                               type="number"
                               min="0"
                               :max="maxSelectableSeeds"
                               class="input" />
                        <small class="hint">
                            {{
                playoffSeedCount > 0
                  ? `種子直通：${playoffTournamentTree.seedSummary}`
                  : `共 ${totalAdvancingFromPools} 人晉級，可抽 0～${maxSelectableSeeds} 位當種子`
                            }}
                        </small>
                    </div>

                    <div class="form-group">
                        <label for="playoff-placement-mode">複賽對戰決定方式</label>
                        <select id="playoff-placement-mode" v-model="playoffPlacementMode" class="input">
                            <option value="random_draw">抽的（隨機抽籤決定種子與位置）</option>
                            <option value="by_rank">排的（各組第1名錯開 · 對別組第2名）</option>
                        </select>
                        <small class="hint">
                            {{
                playoffPlacementMode === 'by_rank'
                  ? '各組第 1 名錯開排列，並與別組第 2 名對戰'
                  : '被抽到種子的直接晉級，其餘先打淘汰賽'
                            }}
                        </small>
                    </div>

                    <div class="form-group full-span">
                        <label for="round-label">預賽階段名稱</label>
                        <input id="round-label"
                               v-model="roundLabel"
                               type="text"
                               class="input"
                               placeholder="例如：預賽 / 小組賽" />
                    </div>
                </div>

                <div class="draw-mode-group">
                    <div class="draw-mode-label">選擇抽籤範圍</div>
                    <div class="draw-primary-btns">
                        <button @click="runOnlyPrelimDraw"
                                :disabled="isSavingDraw"
                                class="btn-draw-prelim"
                                type="button">
                            {{ isSavingDraw ? '💾 儲存中...' : '🎲 只抽預賽' }}
                        </button>
                        <button @click="runPrelimAndPlayoffDraw"
                                :disabled="isSavingDraw"
                                class="btn-draw-both"
                                type="button">
                            {{ isSavingDraw ? '💾 儲存中...' : '🎲 抽預賽＋複賽' }}
                        </button>
                        <button @click="runOnlyPlayoffDraw"
                                :disabled="isSavingDraw"
                                class="btn-draw-playoff"
                                type="button">
                            {{ isSavingDraw ? '💾 儲存中...' : '🏆 只抽複賽' }}
                        </button>
                    </div>
                </div>

                <div class="action-buttons">
                    <button v-if="currentConfig?.matches?.length"
                            @click="rebuildMatchesFromCurrentPools"
                            :disabled="isSavingDraw"
                            class="btn-outline"
                            type="button">
                        🔁 依目前分組重算預賽對戰
                    </button>
                    <button v-if="currentConfig"
                            @click="clearCategoryDraw"
                            :disabled="isSavingDraw"
                            class="btn-danger-outline"
                            type="button">
                        清除此組抽籤
                    </button>
                </div>
            </section>

            <section class="panel">
                <div class="panel-top">
                    <h2>3. 「{{ selectedCategory }}」預賽與複賽對戰預覽</h2>
                    <span v-if="currentConfig" class="meta-time">更新：{{ currentConfig.updatedAt }}</span>
                </div>

                <div v-if="!currentConfig" class="empty-box">
                    尚未針對「{{ selectedCategory }}」執行抽籤。請設定各組晉級數與種子數後點擊上方抽籤按鈕。
                </div>

                <template v-else>
                    <div v-if="currentConfig.pools?.length" class="pools-grid">
                        <div v-for="pool in currentConfig.pools" :key="pool.poolId" class="pool-card">
                            <div class="pool-title">
                                <strong>{{ pool.poolName }}</strong>
                                <span>{{ pool.teams.length }} 隊（取 {{ currentConfig.playoffConfig?.poolAdvanceMap?.[pool.poolId] ?? poolAdvanceMap[pool.poolId] ?? 1 }} 晉級）</span>
                            </div>
                            <ol class="pool-teams">
                                <li v-for="t in pool.teams" :key="t.entryId || t.displayTeamName">
                                    {{ t.displayTeamName }}
                                </li>
                            </ol>
                        </div>
                    </div>

                    <h3 class="matches-heading">
                        預賽循環對戰（共 {{ currentConfig.matches?.length || 0 }} 場）
                    </h3>
                    <div class="matches-list">
                        <div v-for="(m, idx) in (currentConfig.matches || [])" :key="m.drawMatchId" class="match-item">
                            <span class="match-num">第 {{ idx + 1 }} 場</span>
                            <span class="match-pool-tag">{{ m.poolName }}</span>
                            <span class="match-pair">
                                <strong>{{ m.teamA }}</strong>
                                <em class="vs">VS</em>
                                <strong>{{ m.teamB }}</strong>
                            </span>

                            <template v-if="findStageRecordForMatch(m, 'prelim')">
                                <span class="points-pill">
                                    分數：{{ formatPointsOnly(findStageRecordForMatch(m, 'prelim')) }}
                                </span>
                                <span class="winner-pill">
                                    勝：{{ findStageRecordForMatch(m, 'prelim').winner }}
                                </span>
                                <span class="record-time-pill">
                                    存檔：{{ findStageRecordForMatch(m, 'prelim').savedAt }}
                                </span>
                            </template>
                            <span v-else class="unrecorded-pill">尚未存檔</span>
                        </div>
                    </div>

                    <div v-if="prelimDiagramPools.length > 0" class="inline-diagram-block">
                        <h3 class="matches-heading">🔺 「{{ selectedCategory }}」預賽循環圖（含分數）</h3>
                        <div class="poly-grid">
                            <div v-for="pool in prelimDiagramPools" :key="pool.poolId" class="poly-card">
                                <div class="poly-card-top">
                                    <strong>{{ pool.poolName }}</strong>
                                    <span>{{ pool.teamNames.length }} 隊 · 取 {{ pool.advanceCount }} 晉級</span>
                                </div>
                                <svg viewBox="0 0 360 280" class="poly-svg" role="img" :aria-label="`${pool.poolName}循環圖`">
                                    <line v-for="(edge, eIdx) in pool.geometry.edges"
                                          :key="eIdx"
                                          :x1="edge.x1"
                                          :y1="edge.y1"
                                          :x2="edge.x2"
                                          :y2="edge.y2"
                                          class="poly-edge" />
                                    <text :x="pool.geometry.cx"
                                          :y="pool.geometry.cy + 6"
                                          text-anchor="middle"
                                          class="poly-center-label">
                                        {{ pool.shortCode }}
                                    </text>
                                    <g v-for="edge in pool.geometry.edges" :key="`score_${edge.from}_${edge.to}`">
                                        <template v-if="edge.scoreLabel">
                                            <rect :x="edge.midX - 24"
                                                  :y="edge.midY - 8"
                                                  width="48"
                                                  height="15"
                                                  rx="4"
                                                  class="poly-score-bg" />
                                            <text :x="edge.midX"
                                                  :y="edge.midY + 3"
                                                  text-anchor="middle"
                                                  class="poly-score-text">
                                                {{ edge.scoreLabel }}
                                            </text>
                                        </template>
                                    </g>
                                    <g v-for="node in pool.geometry.nodes" :key="node.index">
                                        <circle :cx="node.x" :cy="node.y" r="5.5" class="poly-dot" />
                                        <text :x="node.labelX"
                                              :y="node.labelY"
                                              :text-anchor="node.anchor"
                                              class="poly-team-text">
                                            {{ node.name }}
                                        </text>
                                    </g>
                                </svg>
                            </div>
                        </div>
                    </div>

                    <h3 class="matches-heading playoff-heading">
                        複賽對戰安排（{{ playoffTournamentTree.placementModeLabel }} · 種子：{{ playoffTournamentTree.seedSummary }}，共 {{ currentConfig.playoffMatches?.length || 0 }} 場）
                    </h3>
                    <div v-if="!currentConfig.playoffMatches?.length" class="empty-box small-empty">
                        尚未產生複賽對戰，可點擊左側「🎲 抽預賽＋複賽」或「🏆 只抽複賽」。
                    </div>
                    <div v-else class="matches-list">
                        <div v-for="(pm, pIdx) in currentConfig.playoffMatches" :key="pm.drawMatchId" class="match-item playoff-item">
                            <span class="match-num">複賽{{ pm.playoffNumber || (pIdx + 1) }}</span>
                            <span class="match-playoff-tag">{{ pm.round }}</span>
                            <span class="match-pair">
                                <strong>{{ pm.teamA }}</strong>
                                <em class="vs">VS</em>
                                <strong>{{ pm.teamB }}</strong>
                            </span>

                            <template v-if="findStageRecordForMatch(pm, 'playoff')">
                                <span class="points-pill">
                                    分數：{{ formatPointsOnly(findStageRecordForMatch(pm, 'playoff')) }}
                                </span>
                                <span class="winner-pill">
                                    勝：{{ findStageRecordForMatch(pm, 'playoff').winner }}
                                </span>
                                <span class="record-time-pill">
                                    存檔：{{ findStageRecordForMatch(pm, 'playoff').savedAt }}
                                </span>
                            </template>
                            <span v-else class="unrecorded-pill">尚未存檔</span>
                        </div>
                    </div>

                    <div class="inline-diagram-block">
                        <h3 class="matches-heading playoff-heading">
                            👑 「{{ selectedCategory }}」複賽支線淘汰圖（{{ playoffTournamentTree.placementModeLabel }} · 種子：{{ playoffTournamentTree.seedSummary }}）
                        </h3>

                        <div v-if="playoffTournamentTree.slotCount < 2" class="empty-box small-empty">
                            目前晉級籤位不足 2 隊，無法形成複賽對戰。
                        </div>

                        <div v-else class="tree-scroll-wrap">
                            <div class="coord-canvas"
                                 :style="{
                  width: `${playoffTournamentTree.svgWidth}px`,
                  height: `${playoffTournamentTree.svgHeight}px`
                }">
                                <svg class="coord-svg"
                                     :width="playoffTournamentTree.svgWidth"
                                     :height="playoffTournamentTree.svgHeight"
                                     :viewBox="`0 0 ${playoffTournamentTree.svgWidth} ${playoffTournamentTree.svgHeight}`">
                                    <template v-for="conn in playoffTournamentTree.connectors" :key="conn.id">
                                        <path v-if="conn.type === 'bracket_pair'"
                                              :d="buildPairBracketPath(conn)"
                                              class="bracket-line"
                                              fill="none" />
                                        <line v-else-if="conn.type === 'crown_line'"
                                              :x1="conn.fromX"
                                              :y1="conn.fromY"
                                              :x2="conn.toX"
                                              :y2="conn.toY"
                                              class="bracket-line" />
                                    </template>
                                </svg>

                                <div v-for="slot in playoffTournamentTree.placedSlots"
                                     :key="slot.id"
                                     class="coord-slot-box"
                                     :class="{ 'is-seed': slot.isSeed }"
                                     :style="{
                    left: `${slot.x}px`,
                    top: `${slot.y - slot.height / 2}px`,
                    width: `${slot.width}px`,
                    height: `${slot.height}px`
                  }">
                                    <span class="slot-branch-pill">{{ slot.branchName }}</span>
                                    <span class="slot-name">{{ slot.label }}</span>
                                </div>

                                <div v-for="slot in playoffTournamentTree.placedSlots.filter(s => s.isSeed)"
                                     :key="`bye_lbl_${slot.id}`"
                                     class="coord-bye-tag"
                                     :style="{
                    left: `${slot.x + slot.width + 10}px`,
                    top: `${slot.y}px`
                  }">
                                    直接晉級
                                </div>

                                <div v-for="card in playoffTournamentTree.matchCards"
                                     :key="card.id"
                                     class="coord-match-box"
                                     :class="{ 'is-final-box': card.isFinal, 'has-score': Boolean(card.scoreLabel) }"
                                     :style="{
                    left: `${card.x}px`,
                    top: `${card.y - card.height / 2}px`,
                    width: `${card.width}px`,
                    height: `${card.height}px`
                  }">
                                    <div class="round-match-title">{{ card.label }}</div>
                                    <div class="round-match-matchup" :title="card.matchupText">{{ card.matchupText }}</div>
                                    <div class="round-match-sub">{{ card.subLabel }}</div>
                                </div>

                                <div class="coord-crown-box"
                                     :style="{
                    left: `${playoffTournamentTree.crownBox.x}px`,
                    top: `${playoffTournamentTree.crownBox.y - playoffTournamentTree.crownBox.height / 2}px`,
                    width: `${playoffTournamentTree.crownBox.width}px`,
                    height: `${playoffTournamentTree.crownBox.height}px`
                  }">
                                    <div class="crown-symbol">👑</div>
                                    <div class="crown-label">{{ playoffTournamentTree.crownBox.championName }}</div>
                                </div>
                            </div>
                        </div>
                    </div>
                </template>
            </section>
        </div>

        <!-- 大型配對與組別管理 Modal -->
        <div v-if="rosterModalOpen" class="roster-modal-backdrop" @click.self="closeRosterModal">
            <div class="roster-modal-shell">
                <div class="roster-modal-topbar">
                    <div class="roster-cat-tabs">
                        <button v-for="cat in categories"
                                :key="`mcat_${cat}`"
                                type="button"
                                class="roster-cat-tab"
                                :class="{ active: modalActiveCategory === cat }"
                                @click="modalActiveCategory = cat">
                            {{ cat }}
                        </button>
                    </div>
                    <div class="roster-topbar-right">
                        <button type="button" class="roster-close-btn" @click="closeRosterModal">✕</button>
                    </div>
                </div>

                <div v-if="modalFeedback.text"
                     class="roster-feedback"
                     :class="modalFeedback.type === 'error' ? 'is-err' : 'is-ok'">
                    {{ modalFeedback.text }}
                </div>

                <div class="roster-modal-body">
                    <div class="roster-left-pane">
                        <div class="pane-banner">
                            <span>報名 · {{ modalActiveCategory }}</span>
                            <span class="pane-sub-hint">
                                {{
                  isCurrentModalSingles
                    ? '單打組別：可直接刪除該筆單打報名'
                    : '已配對可拆組；未配對可直接下拉選單配對或刪組合'
                                }}
                            </span>
                        </div>

                        <template v-if="isCurrentModalSingles">
                            <div class="sub-col col-singles-only">
                                <div class="sub-col-title">
                                    <span>已報名名單（{{ modalActiveCategory }}）</span>
                                    <span class="count-pill pill-blue">{{ modalEntriesInCategory.length }}</span>
                                </div>

                                <div v-if="modalEntriesInCategory.length === 0" class="sub-empty">
                                    此單打組別目前尚無已報名人員
                                </div>
                                <div v-else class="roster-card-list">
                                    <div v-for="(item, idx) in modalEntriesInCategory"
                                         :key="`singles_${getEntryKey(item, idx)}`"
                                         class="roster-person-card tone-singles">
                                        <div class="person-top-row">
                                            <span class="person-name">{{ item.displayTeamName }}</span>
                                            <div class="card-top-actions">
                                                <span class="status-chip chip-blue">單打已報名</span>
                                                <button type="button"
                                                        class="btn-card-delete"
                                                        :disabled="isActionSubmitting"
                                                        @click="deleteTeamOrEntry(item, idx)">
                                                    刪除
                                                </button>
                                            </div>
                                        </div>
                                        <div class="person-meta">
                                            <span>組別：{{ modalActiveCategory }}</span>
                                            <template v-if="item.skillLevel">
                                                ·
                                                <span>級數：{{ item.skillLevel }}</span>
                                            </template>
                                        </div>
                                    </div>
                                </div>
                            </div>
                        </template>

                        <template v-else>
                            <div class="reg-split-grid">
                                <div class="sub-col col-paired">
                                    <div class="sub-col-title">
                                        <span>配對組合</span>
                                        <span class="count-pill pill-green">{{ modalPairedEntries.length }}</span>
                                    </div>

                                    <div v-if="modalPairedEntries.length === 0" class="sub-empty">
                                        目前尚無已配對資料
                                    </div>
                                    <div v-else class="roster-card-list">
                                        <div v-for="(item, idx) in modalPairedEntries"
                                             :key="`paired_${getEntryKey(item, idx)}`"
                                             class="roster-person-card tone-paired">
                                            <div class="person-top-row">
                                                <span class="person-name">{{ item.displayTeamName }}</span>
                                                <span class="status-chip chip-green">已配對</span>
                                            </div>
                                            <div class="person-meta">
                                                <span>配對碼：{{ item.pairingCode || item.partnerCode || '已配對完成' }}</span>
                                            </div>
                                            <div class="card-action-bar">
                                                <button type="button"
                                                        class="btn-card-unpair"
                                                        :disabled="isActionSubmitting"
                                                        @click="unpairTeamEntry(item, idx)">
                                                    拆組
                                                </button>
                                            </div>
                                        </div>
                                    </div>
                                </div>

                                <div class="sub-col col-unpaired">
                                    <div class="sub-col-title">
                                        <span>未配對</span>
                                        <span class="count-pill pill-amber">{{ modalUnpairedEntries.length }}</span>
                                    </div>

                                    <div v-if="modalUnpairedEntries.length === 0" class="sub-empty">
                                        此組別目前沒有未配對人員
                                    </div>
                                    <div v-else class="roster-card-list">
                                        <div v-for="(item, idx) in modalUnpairedEntries"
                                             :key="`unpaired_${getEntryKey(item, idx)}`"
                                             class="roster-person-card"
                                             :class="getPairingStatusTone(item).code === 'pending_code' ? 'tone-code' : 'tone-unpaired'">
                                            <div class="person-top-row">
                                                <span class="person-name">{{ item.displayTeamName }}</span>
                                                <div class="card-top-actions">
                                                    <span class="status-chip"
                                                          :class="getPairingStatusTone(item).code === 'pending_code' ? 'chip-amber' : 'chip-rose'">
                                                        {{ getPairingStatusTone(item).label }}
                                                    </span>
                                                    <button type="button"
                                                            class="btn-card-delete"
                                                            :disabled="isActionSubmitting"
                                                            @click="deleteTeamOrEntry(item, idx)">
                                                        刪組合
                                                    </button>
                                                </div>
                                            </div>
                                            <div class="person-meta">
                                                配對碼：{{ item.pairingCode || item.partnerCode || '尚未填寫' }}
                                            </div>

                                            <div class="inline-pair-row">
                                                <select v-model="quickPairTargets[getEntryKey(item, idx)]"
                                                        class="input inline-pair-select">
                                                    <option value="">下拉選擇要配對的人...</option>
                                                    <option v-for="(cand, cIdx) in getPartnerCandidatesFor(item, getEntryKey(item, idx))"
                                                            :key="`cand_${getEntryKey(item, idx)}_${getEntryKey(cand, cIdx)}`"
                                                            :value="getEntryKey(cand, modalUnpairedEntries.indexOf(cand) >= 0 ? modalUnpairedEntries.indexOf(cand) : cIdx)">
                                                        {{ cand.displayTeamName }}
                                                        <template v-if="resolveEntryGender(cand)">
                                                            （{{ resolveEntryGender(cand) }}）
                                                        </template>
                                                    </option>
                                                </select>
                                                <button type="button"
                                                        class="btn-inline-pair"
                                                        :disabled="isActionSubmitting || !quickPairTargets[getEntryKey(item, idx)]"
                                                        @click="pairWithSelectedPartner(item, idx)">
                                                    配對
                                                </button>
                                            </div>
                                        </div>
                                    </div>
                                </div>
                            </div>
                        </template>
                    </div>

                    <div class="roster-right-pane">
                        <div class="right-section-card">
                            <div class="section-header-bar">
                                <div class="section-header-title">
                                    <span>{{ modalActiveCategory }} · 未報名</span>
                                    <span class="count-pill pill-blue">{{ unregisteredForModalCategory.length }}</span>
                                </div>
                                <button type="button"
                                        class="btn-section-collapse"
                                        @click="unregSectionCollapsed = !unregSectionCollapsed">
                                    {{ unregSectionCollapsed ? '展開' : '收折' }}
                                </button>
                            </div>

                            <div v-if="!unregSectionCollapsed" class="section-body-stack">
                                <div class="unreg-list-box">
                                    <div class="unreg-label">尚未參加「{{ modalActiveCategory }}」的選手（點選帶入）</div>
                                    <div v-if="unregisteredForModalCategory.length === 0" class="sub-empty">
                                        所有現有選手皆已參加此組別，可直接輸入新選手。
                                    </div>
                                    <div v-else class="unreg-chips">
                                        <button v-for="pl in unregisteredForModalCategory"
                                                :key="pl.key"
                                                type="button"
                                                class="unreg-chip"
                                                :class="{ 'is-picked': quickAddForm.selectedPlayerKey === pl.key }"
                                                @click="pickUnregisteredPlayer(pl)">
                                            <strong>{{ pl.name }}</strong>
                                            <span>
                                                {{ pl.gender }}
                                                <template v-if="pl.skillLevel !== '未標示'">
                                                    · 級{{ pl.skillLevel }}
                                                </template>
                                            </span>
                                        </button>
                                    </div>
                                </div>

                                <div class="quick-add-box">
                                    <div class="sub-col-title">
                                        <span>新增想參加的組別</span>
                                    </div>

                                    <div class="form-group">
                                        <label>選手姓名</label>
                                        <input v-model.trim="quickAddForm.name"
                                               type="text"
                                               class="input"
                                               placeholder="輸入姓名" />
                                    </div>

                                    <div class="form-grid">
                                        <div class="form-group">
                                            <label>性別</label>
                                            <select v-model="quickAddForm.gender" class="input">
                                                <option value="男">男</option>
                                                <option value="女">女</option>
                                            </select>
                                        </div>
                                        <div class="form-group">
                                            <label>羽球級數</label>
                                            <input v-model.number="quickAddForm.skillLevel"
                                                   type="number"
                                                   min="1"
                                                   max="99"
                                                   class="input" />
                                        </div>
                                    </div>

                                    <div class="form-group">
                                        <label>想參加的組別（可複選）</label>
                                        <div class="add-cat-checks">
                                            <label v-for="cat in categories" :key="`qcat_${cat}`" class="add-cat-check">
                                                <input type="checkbox" :value="cat" v-model="quickAddForm.targetCategories" />
                                                <span>{{ cat }}</span>
                                            </label>
                                        </div>
                                    </div>

                                    <div v-if="quickAddForm.targetCategories.some(c => DOUBLES_CATEGORIES.includes(c))" class="form-group">
                                        <label>配對碼（選填）</label>
                                        <input v-model.trim="quickAddForm.partnerCode"
                                               type="text"
                                               class="input"
                                               placeholder="例如 A12345" />
                                    </div>

                                    <button type="button"
                                            class="btn-add-submit"
                                            :disabled="isActionSubmitting"
                                            @click="submitQuickAddCategories">
                                        {{ isActionSubmitting ? '送出中...' : '＋ 確認新增報名組別' }}
                                    </button>
                                </div>
                            </div>
                        </div>

                        <div class="right-section-card">
                            <div class="section-header-bar">
                                <div class="section-header-title">
                                    <span>人員名單管理（填錯人員刪除）</span>
                                    <span class="count-pill pill-blue">{{ filteredAllPlayersSummary.length }}</span>
                                </div>
                                <div class="section-header-actions">
                                    <button type="button"
                                            class="btn-export-excel"
                                            :disabled="isActionSubmitting"
                                            @click="exportRegistrationsExcel">
                                        📊 匯出 Excel 總名單
                                    </button>
                                    <button type="button"
                                            class="btn-section-collapse"
                                            @click="rosterManageCollapsed = !rosterManageCollapsed">
                                        {{ rosterManageCollapsed ? '展開' : '收折' }}
                                    </button>
                                </div>
                            </div>

                            <div v-if="!rosterManageCollapsed" class="section-body-stack">
                                <div class="gender-filter-tabs">
                                    <button type="button"
                                            class="gender-tab-btn"
                                            :class="{ active: rosterGenderFilter === 'all' }"
                                            @click="rosterGenderFilter = 'all'">
                                        全部（{{ allPlayersSummary.length }}）
                                    </button>
                                    <button type="button"
                                            class="gender-tab-btn is-male"
                                            :class="{ active: rosterGenderFilter === '男' }"
                                            @click="rosterGenderFilter = '男'">
                                        男生（{{ malePlayersCount }}）
                                    </button>
                                    <button type="button"
                                            class="gender-tab-btn is-female"
                                            :class="{ active: rosterGenderFilter === '女' }"
                                            @click="rosterGenderFilter = '女'">
                                        女生（{{ femalePlayersCount }}）
                                    </button>
                                </div>

                                <input v-model.trim="rosterSearchKeyword"
                                       type="text"
                                       class="input roster-search-input"
                                       placeholder="搜尋姓名、配對碼或組別..." />

                                <div v-if="filteredAllPlayersSummary.length === 0" class="sub-empty">
                                    查無符合的人員資料
                                </div>
                                <div v-else class="roster-people-scroll">
                                    <div v-for="pl in filteredAllPlayersSummary"
                                         :key="`rm_${pl.key}`"
                                         class="roster-manage-row">
                                        <div class="roster-manage-info">
                                            <strong>{{ pl.name }}</strong>
                                            <span>
                                                {{ pl.gender }}
                                                <template v-if="pl.skillLevel !== '未標示'">
                                                    · 級{{ pl.skillLevel }}
                                                </template>
                                                <template v-if="pl.pairingCode">
                                                    · 碼:{{ pl.pairingCode }}
                                                </template>
                                            </span>
                                            <div class="roster-manage-cats">
                                                {{ pl.categoriesList.length > 0 ? pl.categoriesList.join('、') : '尚無組別' }}
                                            </div>
                                        </div>
                                        <button type="button"
                                                class="btn-card-delete"
                                                :disabled="isActionSubmitting"
                                                @click="deletePlayerFromRoster(pl)">
                                            刪人員
                                        </button>
                                    </div>
                                </div>
                            </div>
                        </div>
                    </div>
                </div>
            </div>
        </div>

        <ScheduleTimetableModal :open="isTimetableOpen"
                                :draw-configs="drawConfigsByCategory"
                                :match-history="matchHistory"
                                :default-court-count="4"
                                :allow-dispatch="false"
                                @close="isTimetableOpen = false" />
    </div>
</template>

<style scoped>
    .draw-page {
        max-width: 1280px;
        margin: 20px auto;
        padding: 24px;
        background: #f1f5f9;
        border-radius: 16px;
        font-family: sans-serif;
        color: #0f172a;
    }

    .draw-header {
        display: flex;
        justify-content: space-between;
        align-items: center;
        flex-wrap: wrap;
        gap: 12px;
        background: #ffffff;
        padding: 18px 22px;
        border-radius: 12px;
        margin-bottom: 16px;
        box-shadow: 0 2px 8px rgba(0, 0, 0, 0.05);
    }

        .draw-header h1 {
            margin: 0 0 4px 0;
            font-size: 22px;
        }

        .draw-header p {
            margin: 0;
            font-size: 13px;
            color: #64748b;
        }

    .header-actions {
        display: flex;
        gap: 10px;
        flex-wrap: wrap;
    }

    .btn-timetable {
        background: #0f766e;
        color: #ffffff;
        border: none;
        padding: 9px 14px;
        border-radius: 8px;
        font-weight: bold;
        font-size: 13px;
        cursor: pointer;
    }

        .btn-timetable:hover {
            background: #0d9488;
        }

    .btn-primary {
        background: #2563eb;
        color: #ffffff;
        border: none;
        padding: 9px 14px;
        border-radius: 8px;
        font-weight: bold;
        font-size: 13px;
        cursor: pointer;
    }

        .btn-primary:hover {
            background: #1d4ed8;
        }

    .btn-secondary {
        background: #e2e8f0;
        color: #1e293b;
        border: 1px solid #cbd5e1;
        padding: 9px 14px;
        border-radius: 8px;
        font-weight: bold;
        font-size: 13px;
        cursor: pointer;
    }

        .btn-secondary:hover {
            background: #cbd5e1;
        }

    .status-banner {
        background: #dcfce7;
        color: #166534;
        border: 1px solid #86efac;
        padding: 10px 16px;
        border-radius: 8px;
        margin-bottom: 14px;
        font-size: 14px;
        font-weight: bold;
    }

    .error-banner {
        background: #fef2f2;
        color: #b91c1c;
        border: 1px solid #fecaca;
        padding: 10px 16px;
        border-radius: 8px;
        margin-bottom: 14px;
        font-size: 14px;
    }

    .category-bar {
        display: flex;
        flex-wrap: wrap;
        gap: 8px;
        margin-bottom: 18px;
    }

    .cat-pill {
        display: inline-flex;
        align-items: center;
        gap: 6px;
        padding: 8px 14px;
        border-radius: 999px;
        border: 1px solid #cbd5e1;
        background: #ffffff;
        color: #334155;
        font-weight: bold;
        font-size: 13px;
        cursor: pointer;
    }

        .cat-pill.active {
            background: #2563eb;
            color: #ffffff;
            border-color: #2563eb;
        }

    .cat-badge {
        background: rgba(15, 23, 42, 0.08);
        padding: 2px 7px;
        border-radius: 999px;
        font-size: 11px;
    }

    .cat-pill.active .cat-badge {
        background: rgba(255, 255, 255, 0.25);
    }

    .drawn-dot {
        background: #16a34a;
        color: #ffffff;
        border-radius: 50%;
        width: 16px;
        height: 16px;
        font-size: 11px;
        display: inline-flex;
        align-items: center;
        justify-content: center;
    }

    .draw-grid {
        display: grid;
        grid-template-columns: minmax(330px, 1.05fr) minmax(0, 1.35fr);
        gap: 20px;
        align-items: start;
    }

    .panel {
        min-width: 0;
        background: #ffffff;
        padding: 20px;
        border-radius: 12px;
        box-shadow: 0 2px 8px rgba(0, 0, 0, 0.05);
    }

        .panel h2 {
            margin: 0 0 12px 0;
            font-size: 17px;
            line-height: 1.35;
        }

    .panel-top {
        display: flex;
        justify-content: space-between;
        align-items: center;
        gap: 10px;
        margin-bottom: 12px;
        flex-wrap: wrap;
    }

        .panel-top h2 {
            margin: 0;
            min-width: 0;
        }

    .btn-roster-hub {
        background: #2563eb;
        color: #ffffff;
        border: none;
        border-radius: 8px;
        padding: 6px 12px;
        font-size: 12.5px;
        font-weight: bold;
        cursor: pointer;
        white-space: nowrap;
        flex-shrink: 0;
    }

        .btn-roster-hub:hover {
            background: #1d4ed8;
        }

    .unpaired-notice {
        background: #fffbeb;
        border: 1px solid #fde68a;
        color: #92400e;
        border-radius: 8px;
        padding: 7px 10px;
        font-size: 12px;
        margin-bottom: 8px;
    }

    .unpaired-tag {
        background: #fef3c7;
        color: #b45309;
        border: 1px solid #fcd34d;
        padding: 1px 6px;
        border-radius: 999px;
        font-size: 11px;
        font-weight: bold;
        flex-shrink: 0;
    }

    .meta-time {
        font-size: 12px;
        color: #64748b;
        white-space: nowrap;
    }

    .empty-box {
        background: #f8fafc;
        border: 1px dashed #cbd5e1;
        border-radius: 8px;
        padding: 24px;
        text-align: center;
        color: #64748b;
        font-size: 14px;
    }

    .small-empty {
        padding: 14px;
        font-size: 13px;
    }

    .entry-list {
        display: flex;
        flex-direction: column;
        gap: 6px;
        max-height: 190px;
        overflow-y: auto;
    }

    .entry-item {
        display: flex;
        align-items: center;
        gap: 8px;
        padding: 7px 10px;
        background: #f8fafc;
        border: 1px solid #e2e8f0;
        border-radius: 6px;
        font-size: 13px;
        min-width: 0;
    }

    .entry-index {
        color: #64748b;
        font-weight: bold;
        font-size: 12px;
        flex-shrink: 0;
    }

    .entry-name {
        font-weight: bold;
        flex: 1;
        min-width: 0;
        overflow: hidden;
        text-overflow: ellipsis;
        white-space: nowrap;
    }

    .entry-sub {
        font-size: 12px;
        color: #475569;
        background: #e2e8f0;
        padding: 2px 6px;
        border-radius: 4px;
        flex-shrink: 0;
    }

    .divider {
        border: none;
        border-top: 1px solid #e2e8f0;
        margin: 18px 0;
    }

    .form-grid {
        display: grid;
        grid-template-columns: repeat(2, minmax(0, 1fr));
        gap: 12px;
    }

    .half-split-row {
        display: grid;
        grid-template-columns: minmax(108px, 0.85fr) minmax(156px, 1.15fr);
        gap: 10px;
        align-items: start;
    }

        .half-split-row > .form-group {
            min-width: 0;
            margin-bottom: 0;
        }

            .half-split-row > .form-group label {
                white-space: nowrap;
            }

    .form-group {
        display: flex;
        flex-direction: column;
        gap: 5px;
        margin-bottom: 8px;
        min-width: 0;
    }

        .form-group.full-span {
            grid-column: 1 / -1;
        }

        .form-group label {
            font-size: 13px;
            font-weight: bold;
            color: #334155;
        }

    .advance-header-row {
        display: flex;
        justify-content: space-between;
        align-items: center;
        gap: 8px;
        flex-wrap: wrap;
    }

    .quick-set-btns {
        display: flex;
        gap: 6px;
    }

    .mini-preset {
        background: #f1f5f9;
        border: 1px solid #cbd5e1;
        color: #334155;
        border-radius: 6px;
        padding: 2px 8px;
        font-size: 11px;
        font-weight: bold;
        cursor: pointer;
    }

    .pool-advance-grid {
        display: grid;
        grid-template-columns: repeat(auto-fill, minmax(150px, 1fr));
        gap: 8px;
        background: #f8fafc;
        border: 1px solid #e2e8f0;
        border-radius: 8px;
        padding: 10px;
    }

    .pool-advance-item {
        display: flex;
        align-items: center;
        justify-content: space-between;
        gap: 6px;
        background: #ffffff;
        border: 1px solid #cbd5e1;
        border-radius: 6px;
        padding: 6px 8px;
    }

    .pool-adv-name {
        font-size: 12px;
        font-weight: bold;
        color: #1e293b;
    }

        .pool-adv-name small {
            color: #64748b;
            font-weight: normal;
        }

    .advance-num-input {
        width: 56px;
        padding: 4px 6px;
        font-size: 13px;
        text-align: center;
    }

    .input {
        padding: 8px 10px;
        border: 1px solid #cbd5e1;
        border-radius: 8px;
        font-size: 13px;
        background: #ffffff;
        width: 100%;
        box-sizing: border-box;
    }

    .hint {
        font-size: 11px;
        color: #64748b;
    }

    .draw-mode-group {
        margin-top: 14px;
        background: #f8fafc;
        border: 1px solid #cbd5e1;
        border-radius: 10px;
        padding: 12px;
    }

    .draw-mode-label {
        font-size: 12px;
        font-weight: 800;
        color: #475569;
        margin-bottom: 8px;
    }

    .draw-primary-btns {
        display: grid;
        grid-template-columns: repeat(3, minmax(0, 1fr));
        gap: 8px;
    }

    .btn-draw-prelim {
        background: #0284c7;
        color: #ffffff;
        border: none;
        padding: 10px 10px;
        border-radius: 8px;
        font-weight: 800;
        font-size: 13px;
        cursor: pointer;
        transition: background 0.15s ease;
    }

        .btn-draw-prelim:hover:not(:disabled) {
            background: #0369a1;
        }

    .btn-draw-both {
        background: #16a34a;
        color: #ffffff;
        border: none;
        padding: 10px 10px;
        border-radius: 8px;
        font-weight: 800;
        font-size: 13px;
        cursor: pointer;
        transition: background 0.15s ease;
    }

        .btn-draw-both:hover:not(:disabled) {
            background: #15803d;
        }

    .btn-draw-playoff {
        background: #7c3aed;
        color: #ffffff;
        border: none;
        padding: 10px 10px;
        border-radius: 8px;
        font-weight: 800;
        font-size: 13px;
        cursor: pointer;
        transition: background 0.15s ease;
    }

        .btn-draw-playoff:hover:not(:disabled) {
            background: #6d28d9;
        }

        .btn-draw-prelim:disabled,
        .btn-draw-both:disabled,
        .btn-draw-playoff:disabled {
            opacity: 0.55;
            cursor: not-allowed;
        }

    .action-buttons {
        display: flex;
        flex-wrap: wrap;
        gap: 8px;
        margin-top: 10px;
    }

    .btn-outline {
        background: #eff6ff;
        color: #1d4ed8;
        border: 1px solid #93c5fd;
        padding: 8px 12px;
        border-radius: 8px;
        font-weight: bold;
        font-size: 13px;
        cursor: pointer;
    }

    .btn-danger-outline {
        background: #fef2f2;
        color: #dc2626;
        border: 1px solid #fecaca;
        padding: 8px 12px;
        border-radius: 8px;
        font-weight: bold;
        font-size: 13px;
        cursor: pointer;
    }

    .pools-grid {
        display: grid;
        grid-template-columns: repeat(auto-fill, minmax(170px, 1fr));
        gap: 10px;
        margin-bottom: 14px;
    }

    .pool-card {
        background: #f8fafc;
        border: 1px solid #cbd5e1;
        border-radius: 8px;
        padding: 10px;
    }

    .pool-title {
        display: flex;
        justify-content: space-between;
        align-items: center;
        margin-bottom: 6px;
        padding-bottom: 4px;
        border-bottom: 1px solid #e2e8f0;
        font-size: 12px;
        color: #1e3a8a;
    }

    .pool-teams {
        margin: 0;
        padding-left: 18px;
        font-size: 12px;
        line-height: 1.55;
    }

    .matches-heading {
        margin: 12px 0 8px 0;
        font-size: 14px;
    }

    .playoff-heading {
        color: #5b21b6;
        margin-top: 16px;
    }

    .matches-list {
        display: flex;
        flex-direction: column;
        gap: 6px;
        max-height: 210px;
        overflow-y: auto;
    }

    .match-item {
        display: flex;
        align-items: center;
        gap: 8px;
        padding: 7px 11px;
        background: #f8fafc;
        border: 1px solid #e2e8f0;
        border-radius: 8px;
        font-size: 13px;
        flex-wrap: wrap;
    }

    .playoff-item {
        background: #faf5ff;
        border-color: #e9d5ff;
    }

    .match-num {
        font-size: 12px;
        color: #64748b;
        font-weight: bold;
    }

    .match-pool-tag {
        background: #dbeafe;
        color: #1d4ed8;
        padding: 2px 8px;
        border-radius: 6px;
        font-size: 11px;
        font-weight: bold;
    }

    .match-playoff-tag {
        background: #ede9fe;
        color: #5b21b6;
        padding: 2px 8px;
        border-radius: 6px;
        font-size: 11px;
        font-weight: bold;
    }

    .match-pair {
        flex: 1;
        min-width: 0;
    }

    .vs {
        color: #ef4444;
        font-style: normal;
        font-weight: bold;
        margin: 0 6px;
        font-size: 12px;
    }

    .points-pill {
        background: #e0f2fe;
        color: #0369a1;
        padding: 2px 8px;
        border-radius: 6px;
        font-size: 11.5px;
        font-weight: bold;
        font-family: monospace;
    }

    .winner-pill {
        background: #fef3c7;
        color: #b45309;
        padding: 2px 8px;
        border-radius: 6px;
        font-size: 11.5px;
        font-weight: bold;
    }

    .record-time-pill {
        background: #f1f5f9;
        color: #475569;
        padding: 2px 7px;
        border-radius: 6px;
        font-size: 11px;
        font-family: monospace;
    }

    .unrecorded-pill {
        background: #f8fafc;
        color: #94a3b8;
        border: 1px dashed #cbd5e1;
        padding: 2px 7px;
        border-radius: 6px;
        font-size: 11px;
    }

    .inline-diagram-block {
        margin-top: 14px;
        padding: 12px;
        background: #f8fafc;
        border: 1px solid #cbd5e1;
        border-radius: 10px;
    }

        .inline-diagram-block .matches-heading {
            margin-top: 0;
        }

    .poly-grid {
        display: grid;
        grid-template-columns: repeat(auto-fit, minmax(260px, 1fr));
        gap: 10px;
    }

    .poly-card {
        background: #ffffff;
        border: 1px solid #cbd5e1;
        border-radius: 8px;
        padding: 8px;
    }

    .poly-card-top {
        display: flex;
        justify-content: space-between;
        font-size: 12px;
        color: #1e293b;
        border-bottom: 1px solid #e2e8f0;
        padding-bottom: 4px;
        margin-bottom: 4px;
    }

    .poly-svg {
        width: 100%;
        max-height: 230px;
    }

    .poly-edge {
        stroke: #1e293b;
        stroke-width: 1.7;
    }

    .poly-center-label {
        font-size: 20px;
        font-weight: 800;
        fill: #0f172a;
    }

    .poly-score-bg {
        fill: #e0f2fe;
        stroke: #0284c7;
        stroke-width: 1;
    }

    .poly-score-text {
        font-size: 10px;
        font-weight: 800;
        fill: #0369a1;
        font-family: monospace;
    }

    .poly-dot {
        fill: #2563eb;
    }

    .poly-team-text {
        font-size: 11.5px;
        font-weight: 700;
        fill: #0f172a;
    }

    .tree-scroll-wrap {
        overflow-x: auto;
        background: #ffffff;
        border: 1px solid #cbd5e1;
        border-radius: 8px;
        padding: 8px;
    }

    .coord-canvas {
        position: relative;
    }

    .coord-svg {
        position: absolute;
        left: 0;
        top: 0;
        pointer-events: none;
    }

    .bracket-line {
        stroke: #0f172a;
        stroke-width: 2;
        stroke-linejoin: round;
        stroke-linecap: round;
    }

    .coord-slot-box {
        position: absolute;
        border: 2px solid #0f172a;
        background: #ffffff;
        border-radius: 4px;
        padding: 4px 8px;
        font-size: 11px;
        display: flex;
        flex-direction: column;
        justify-content: center;
        gap: 1px;
        box-sizing: border-box;
    }

        .coord-slot-box.is-seed {
            border-color: #7c3aed;
            background: #faf5ff;
        }

    .slot-branch-pill {
        font-size: 9.5px;
        font-weight: bold;
        color: #4f46e5;
    }

    .slot-name {
        font-weight: bold;
        color: #0f172a;
        white-space: nowrap;
        overflow: hidden;
        text-overflow: ellipsis;
    }

    .coord-bye-tag {
        position: absolute;
        transform: translateY(-50%);
        background: #faf5ff;
        color: #6d28d9;
        border: 1px solid #ddd6fe;
        border-radius: 999px;
        padding: 1px 8px;
        font-size: 10px;
        font-weight: bold;
        white-space: nowrap;
    }

    .coord-match-box {
        position: absolute;
        border: 1.5px solid #334155;
        background: #f8fafc;
        border-radius: 4px;
        padding: 4px 8px;
        font-size: 10.5px;
        line-height: 1.25;
        display: flex;
        flex-direction: column;
        justify-content: center;
        gap: 1px;
        box-sizing: border-box;
    }

        .coord-match-box.has-score {
            border-color: #0284c7;
            background: #f0f9ff;
        }

        .coord-match-box.is-final-box {
            border-color: #d97706;
            background: #fffbeb;
        }

    .round-match-title {
        font-weight: bold;
        color: #0f172a;
    }

    .round-match-matchup {
        font-size: 10px;
        font-weight: 700;
        color: #1e293b;
        white-space: nowrap;
        overflow: hidden;
        text-overflow: ellipsis;
    }

    .round-match-sub {
        font-size: 9.5px;
        color: #0369a1;
        font-weight: bold;
        white-space: nowrap;
        overflow: hidden;
        text-overflow: ellipsis;
    }

    .coord-crown-box {
        position: absolute;
        display: flex;
        flex-direction: column;
        align-items: center;
        justify-content: center;
        background: #fffbeb;
        border: 1.5px solid #f59e0b;
        border-radius: 8px;
        box-sizing: border-box;
        padding: 4px;
    }

    .crown-symbol {
        font-size: 24px;
        line-height: 1;
    }

    .crown-label {
        font-size: 11px;
        font-weight: 800;
        color: #b45309;
        margin-top: 2px;
        max-width: 100%;
        white-space: nowrap;
        overflow: hidden;
        text-overflow: ellipsis;
    }

    .roster-modal-backdrop {
        position: fixed;
        inset: 0;
        background: rgba(15, 23, 42, 0.52);
        backdrop-filter: blur(2px);
        display: flex;
        align-items: center;
        justify-content: center;
        padding: 20px;
        z-index: 1200;
    }

    .roster-modal-shell {
        width: 100%;
        max-width: 1140px;
        max-height: 90vh;
        display: flex;
        flex-direction: column;
        background: #f8fafc;
        border: 1px solid #cbd5e1;
        border-radius: 16px;
        padding: 16px;
        box-shadow: 0 24px 60px rgba(15, 23, 42, 0.24);
        overflow: hidden;
    }

    .roster-modal-topbar {
        display: flex;
        justify-content: space-between;
        align-items: center;
        gap: 10px;
        flex-wrap: wrap;
        margin-bottom: 12px;
    }

    .roster-cat-tabs {
        display: flex;
        flex-wrap: wrap;
        gap: 6px;
    }

    .roster-cat-tab {
        background: #ffffff;
        color: #475569;
        border: 1px solid #cbd5e1;
        border-radius: 8px;
        padding: 6px 12px;
        font-size: 12.5px;
        font-weight: 700;
        cursor: pointer;
        transition: all 0.15s ease;
    }

        .roster-cat-tab:hover {
            border-color: #94a3b8;
            color: #0f172a;
        }

        .roster-cat-tab.active {
            background: #2563eb;
            border-color: #2563eb;
            color: #ffffff;
        }

    .roster-topbar-right {
        display: flex;
        align-items: center;
        gap: 8px;
    }

    .roster-close-btn {
        background: #ffffff;
        color: #475569;
        border: 1px solid #cbd5e1;
        border-radius: 8px;
        width: 30px;
        height: 30px;
        font-size: 14px;
        font-weight: 700;
        cursor: pointer;
    }

        .roster-close-btn:hover {
            background: #fee2e2;
            border-color: #fca5a5;
            color: #b91c1c;
        }

    .roster-feedback {
        padding: 8px 12px;
        border-radius: 8px;
        font-size: 12.5px;
        font-weight: 700;
        margin-bottom: 10px;
    }

        .roster-feedback.is-ok {
            background: #ecfdf5;
            border: 1px solid #a7f3d0;
            color: #065f46;
        }

        .roster-feedback.is-err {
            background: #fef2f2;
            border: 1px solid #fecaca;
            color: #991b1b;
        }

    .roster-modal-body {
        flex: 1;
        min-height: 0;
        display: grid;
        grid-template-columns: 1.35fr 1fr;
        gap: 14px;
        background: #eef2f6;
        border: 1px solid #e2e8f0;
        border-radius: 12px;
        padding: 14px;
        overflow-y: auto;
    }

    .roster-left-pane,
    .roster-right-pane {
        display: flex;
        flex-direction: column;
        gap: 10px;
        background: #ffffff;
        border: 1px solid #e2e8f0;
        border-radius: 12px;
        padding: 14px;
    }

    .right-section-card {
        border: 1px solid #e2e8f0;
        border-radius: 10px;
        padding: 11px 12px;
        background: #ffffff;
        display: flex;
        flex-direction: column;
        gap: 9px;
    }

    .section-header-bar {
        display: flex;
        justify-content: space-between;
        align-items: center;
        gap: 8px;
        flex-wrap: wrap;
    }

    .section-header-title {
        display: inline-flex;
        align-items: center;
        gap: 6px;
        font-size: 13.5px;
        font-weight: 800;
        color: #0f172a;
    }

    .section-header-actions {
        display: inline-flex;
        align-items: center;
        gap: 6px;
        flex-wrap: wrap;
    }

    .btn-export-excel {
        background: #ecfdf5;
        color: #047857;
        border: 1px solid #6ee7b7;
        border-radius: 7px;
        padding: 4px 9px;
        font-size: 11.5px;
        font-weight: 700;
        cursor: pointer;
        transition: all 0.12s ease;
        white-space: nowrap;
    }

        .btn-export-excel:hover:not(:disabled) {
            background: #059669;
            border-color: #059669;
            color: #ffffff;
        }

        .btn-export-excel:disabled {
            opacity: 0.5;
            cursor: not-allowed;
        }

    .btn-section-collapse {
        background: #f8fafc;
        color: #334155;
        border: 1px solid #cbd5e1;
        border-radius: 7px;
        padding: 4px 9px;
        font-size: 11.5px;
        font-weight: 700;
        cursor: pointer;
        transition: all 0.12s ease;
    }

        .btn-section-collapse:hover {
            background: #eff6ff;
            border-color: #93c5fd;
            color: #1d4ed8;
        }

    .section-body-stack {
        display: flex;
        flex-direction: column;
        gap: 9px;
        padding-top: 4px;
        border-top: 1px solid #f1f5f9;
    }

    .pane-banner {
        display: flex;
        justify-content: space-between;
        align-items: center;
        gap: 8px;
        font-size: 14.5px;
        font-weight: 800;
        color: #0f172a;
        padding-bottom: 8px;
        border-bottom: 1px solid #e2e8f0;
        flex-wrap: wrap;
    }

    .pane-sub-hint {
        font-size: 11.5px;
        font-weight: 500;
        color: #64748b;
    }

    .reg-split-grid {
        display: grid;
        grid-template-columns: 1fr 1fr;
        gap: 12px;
        flex: 1;
        min-height: 0;
    }

    .sub-col {
        display: flex;
        flex-direction: column;
        gap: 8px;
        border-right: 1px solid #e2e8f0;
        padding-right: 12px;
    }

        .sub-col.col-unpaired,
        .sub-col.col-singles-only {
            border-right: none;
            padding-right: 0;
        }

    .sub-col-title {
        display: flex;
        justify-content: space-between;
        align-items: center;
        font-size: 13px;
        font-weight: 800;
        color: #1e293b;
    }

    .count-pill {
        padding: 2px 8px;
        border-radius: 999px;
        font-size: 11px;
        font-weight: 700;
    }

    .pill-green {
        background: #d1fae5;
        color: #065f46;
    }

    .pill-amber {
        background: #fef3c7;
        color: #92400e;
    }

    .pill-blue {
        background: #dbeafe;
        color: #1e40af;
    }

    .sub-empty {
        font-size: 12px;
        color: #64748b;
        background: #f8fafc;
        border: 1px dashed #cbd5e1;
        border-radius: 8px;
        padding: 12px 10px;
        text-align: center;
    }

    .roster-card-list {
        display: flex;
        flex-direction: column;
        gap: 8px;
        max-height: 440px;
        overflow-y: auto;
    }

    .roster-person-card {
        border-radius: 9px;
        padding: 9px 11px;
        border: 1px solid transparent;
        display: flex;
        flex-direction: column;
        gap: 6px;
    }

        .roster-person-card.tone-paired {
            background: #f0fdf4;
            border-color: #86efac;
            color: #14532d;
        }

        .roster-person-card.tone-code {
            background: #fffbeb;
            border-color: #fcd34d;
            color: #78350f;
        }

        .roster-person-card.tone-unpaired {
            background: #fff1f2;
            border-color: #fecdd3;
            color: #881337;
        }

        .roster-person-card.tone-singles {
            background: #f8fafc;
            border-color: #cbd5e1;
            color: #0f172a;
        }

    .person-top-row {
        display: flex;
        justify-content: space-between;
        align-items: center;
        gap: 6px;
    }

    .person-name {
        font-size: 13px;
        font-weight: 800;
    }

    .card-top-actions {
        display: inline-flex;
        align-items: center;
        gap: 5px;
    }

    .status-chip {
        font-size: 10.5px;
        font-weight: 700;
        padding: 2px 7px;
        border-radius: 999px;
    }

    .chip-green {
        background: #dcfce7;
        color: #166534;
    }

    .chip-amber {
        background: #fef3c7;
        color: #b45309;
    }

    .chip-rose {
        background: #ffe4e6;
        color: #be123c;
    }

    .chip-blue {
        background: #dbeafe;
        color: #1d4ed8;
    }

    .person-meta {
        font-size: 11.5px;
        opacity: 0.9;
    }

    .card-action-bar {
        display: flex;
        gap: 6px;
        justify-content: flex-end;
    }

    .btn-card-unpair {
        background: #ffffff;
        color: #92400e;
        border: 1px solid #f59e0b;
        border-radius: 6px;
        padding: 3px 8px;
        font-size: 11px;
        font-weight: 700;
        cursor: pointer;
    }

        .btn-card-unpair:hover:not(:disabled) {
            background: #fef3c7;
        }

    .btn-card-delete {
        background: #ffffff;
        color: #b91c1c;
        border: 1px solid #fca5a5;
        border-radius: 6px;
        padding: 3px 8px;
        font-size: 11px;
        font-weight: 700;
        cursor: pointer;
        white-space: nowrap;
    }

        .btn-card-delete:hover:not(:disabled) {
            background: #fee2e2;
        }

    .inline-pair-row {
        display: flex;
        gap: 6px;
        align-items: center;
        margin-top: 2px;
    }

    .inline-pair-select {
        flex: 1;
        min-width: 0;
        padding: 5px 7px;
        font-size: 12px;
    }

    .btn-inline-pair {
        background: #2563eb;
        color: #ffffff;
        border: none;
        border-radius: 7px;
        padding: 6px 10px;
        font-size: 12px;
        font-weight: 700;
        cursor: pointer;
        white-space: nowrap;
    }

        .btn-inline-pair:hover:not(:disabled) {
            background: #1d4ed8;
        }

        .btn-inline-pair:disabled,
        .btn-card-delete:disabled,
        .btn-card-unpair:disabled {
            opacity: 0.5;
            cursor: not-allowed;
        }

    .unreg-list-box {
        background: #f8fafc;
        border: 1px solid #e2e8f0;
        border-radius: 9px;
        padding: 9px;
    }

    .unreg-label {
        font-size: 11.5px;
        font-weight: 700;
        color: #475569;
        margin-bottom: 6px;
    }

    .unreg-chips {
        display: flex;
        flex-wrap: wrap;
        gap: 6px;
        max-height: 92px;
        overflow-y: auto;
    }

    .unreg-chip {
        display: inline-flex;
        align-items: center;
        gap: 5px;
        background: #ffffff;
        border: 1px solid #cbd5e1;
        border-radius: 999px;
        padding: 4px 10px;
        font-size: 11.5px;
        color: #1e293b;
        cursor: pointer;
        transition: all 0.12s ease;
    }

        .unreg-chip:hover {
            border-color: #93c5fd;
            background: #f8fafc;
        }

        .unreg-chip.is-picked {
            background: #eff6ff;
            border-color: #2563eb;
            color: #1d4ed8;
        }

    .quick-add-box {
        display: flex;
        flex-direction: column;
        gap: 6px;
        padding-top: 4px;
    }

    .add-cat-checks {
        display: flex;
        flex-wrap: wrap;
        gap: 6px 10px;
        background: #f8fafc;
        border: 1px solid #e2e8f0;
        border-radius: 8px;
        padding: 8px;
    }

    .add-cat-check {
        display: inline-flex;
        align-items: center;
        gap: 4px;
        font-size: 12px;
        color: #334155;
        cursor: pointer;
    }

    .btn-add-submit {
        background: #059669;
        color: #ffffff;
        border: none;
        border-radius: 8px;
        padding: 8px 12px;
        font-size: 12.5px;
        font-weight: 700;
        cursor: pointer;
    }

        .btn-add-submit:hover {
            background: #047857;
        }

    .gender-filter-tabs {
        display: grid;
        grid-template-columns: repeat(3, 1fr);
        gap: 6px;
    }

    .gender-tab-btn {
        background: #f8fafc;
        color: #475569;
        border: 1px solid #cbd5e1;
        border-radius: 7px;
        padding: 5px 8px;
        font-size: 11.5px;
        font-weight: 700;
        cursor: pointer;
        transition: all 0.12s ease;
    }

        .gender-tab-btn:hover {
            background: #f1f5f9;
            color: #0f172a;
        }

        .gender-tab-btn.active {
            background: #2563eb;
            border-color: #2563eb;
            color: #ffffff;
        }

        .gender-tab-btn.is-male.active {
            background: #0284c7;
            border-color: #0284c7;
            color: #ffffff;
        }

        .gender-tab-btn.is-female.active {
            background: #db2777;
            border-color: #db2777;
            color: #ffffff;
        }

    .roster-search-input {
        padding: 6px 9px;
        font-size: 12px;
    }

    .roster-people-scroll {
        display: flex;
        flex-direction: column;
        gap: 6px;
        max-height: 300px;
        overflow-y: auto;
    }

    .roster-manage-row {
        display: flex;
        justify-content: space-between;
        align-items: center;
        gap: 8px;
        background: #f8fafc;
        border: 1px solid #e2e8f0;
        border-radius: 8px;
        padding: 7px 9px;
        font-size: 12px;
    }

    .roster-manage-info {
        display: flex;
        flex-direction: column;
        gap: 2px;
        min-width: 0;
    }

        .roster-manage-info span {
            font-size: 11px;
            color: #475569;
        }

    .roster-manage-cats {
        font-size: 11px;
        color: #1d4ed8;
        white-space: nowrap;
        overflow: hidden;
        text-overflow: ellipsis;
    }

    @media (max-width: 900px) {
        .draw-grid,
        .form-grid,
        .half-split-row,
        .draw-primary-btns,
        .roster-modal-body,
        .reg-split-grid {
            grid-template-columns: 1fr;
        }

        .sub-col {
            border-right: none;
            padding-right: 0;
            border-bottom: 1px solid #e2e8f0;
            padding-bottom: 12px;
        }
    }
</style>