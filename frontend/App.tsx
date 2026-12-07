import React, { useCallback, useEffect, useRef, useState } from 'react';
import {
  ActivityIndicator,
  Alert,
  BackHandler,
  Image,
  KeyboardAvoidingView,
  Modal,
  Platform,
  Pressable,
  RefreshControl,
  ScrollView,
  StatusBar,
  Text,
  TextInput,
  TextInputProps,
  View,
} from 'react-native';
import { SafeAreaProvider, SafeAreaView } from 'react-native-safe-area-context';
import {
  API,
  ApiError,
  currentSession,
  observeSession,
  parseIngredients,
  pickPhoto,
  Recipe,
  request,
  restoreSession,
  setSession,
  Shopping,
  Tokens,
  units,
} from './src/api';
import { C, s } from './src/styles';
import OrderScreen from './src/OrderScreen';
import PriceComparisonScreen from './src/PriceComparisonScreen';

type Tab = 'recipes' | 'favorites' | 'shopping' | 'profile';
type Filter = 'Все' | 'Завтрак' | 'До 20 мин' | 'Мои';
const tabs: { id: Tab; icon: string; label: string }[] = [
  { id: 'recipes', icon: '▦', label: 'Рецепты' },
  { id: 'favorites', icon: '♡', label: 'Избранное' },
  { id: 'shopping', icon: '✓', label: 'Покупки' },
  { id: 'profile', icon: '◉', label: 'Профиль' },
];
const difficulty: Record<string, string> = {
  easy: 'Просто',
  medium: 'Средне',
  hard: 'Сложно',
};
const colors = ['#E8D8BD', '#DAE0CD', '#EDCDBE', '#DDD9C6', '#E6D8C9'];
const emoji = (title: string) =>
  /паст/i.test(title)
    ? '🍝'
    : /суп/i.test(title)
    ? '🥣'
    : /салат/i.test(title)
    ? '🥗'
    : /сырник/i.test(title)
    ? '🥞'
    : /овсян/i.test(title)
    ? '🥣'
    : /омлет/i.test(title)
    ? '🍳'
    : /картоф/i.test(title)
    ? '🥔'
    : '🍲';

function Button({
  title,
  onPress,
  secondary = false,
  disabled = false,
}: {
  title: string;
  onPress: () => void;
  secondary?: boolean;
  disabled?: boolean;
}) {
  return (
    <Pressable
      accessibilityRole="button"
      onPress={onPress}
      disabled={disabled}
      style={[s.button, secondary && s.secondary, disabled && s.disabled]}
    >
      <Text style={[s.buttonText, secondary && s.secondaryText]}>{title}</Text>
    </Pressable>
  );
}
function Field({ label, ...props }: TextInputProps & { label: string }) {
  return (
    <View>
      <Text style={s.label}>{label}</Text>
      <TextInput
        placeholderTextColor="#97988D"
        autoCorrect={false}
        {...props}
        style={[s.input, props.multiline && s.multiline, props.style]}
        accessibilityLabel={label}
      />
    </View>
  );
}
function Empty({
  icon,
  title,
  text,
  action,
}: {
  icon: string;
  title: string;
  text: string;
  action?: React.ReactNode;
}) {
  return (
    <View style={s.empty}>
      <Text style={s.emptyIcon}>{icon}</Text>
      <Text style={s.emptyTitle}>{title}</Text>
      <Text style={s.emptyText}>{text}</Text>
      {action}
    </View>
  );
}
function Art({ recipe, big = false }: { recipe: Recipe; big?: boolean }) {
  const [failed, setFailed] = useState(false);
  const index =
    recipe.title.split('').reduce((n, c) => n + c.charCodeAt(0), 0) %
    colors.length;
  return (
    <View style={[s.art, big && s.artBig, { backgroundColor: colors[index] }]}>
      <View style={s.artCircle} />
      <Text style={[s.emoji, big && s.emojiBig]}>{emoji(recipe.title)}</Text>
      {recipe.photoId && !failed && (
        <Image
          accessibilityLabel={`Фото: ${recipe.title}`}
          onError={() => setFailed(true)}
          source={{
            uri: `${API}/photos/${recipe.photoId}`,
            headers: currentSession()
              ? { Authorization: `Bearer ${currentSession()!.accessToken}` }
              : undefined,
          }}
          style={s.image}
          resizeMode="cover"
        />
      )}
    </View>
  );
}
function Notice({
  message,
  error,
  dismiss,
}: {
  message: string;
  error: boolean;
  dismiss: () => void;
}) {
  return (
    <Pressable
      accessibilityRole="button"
      accessibilityLabel="Скрыть уведомление"
      onPress={dismiss}
      style={[s.notice, error && s.noticeError]}
    >
      <Text style={s.noticeText}>{message}</Text>
      <Text style={s.muted}>×</Text>
    </Pressable>
  );
}

export default function App() {
  return (
    <SafeAreaProvider>
      <RecipeApp />
    </SafeAreaProvider>
  );
}
function RecipeApp() {
  const [tab, setTab] = useState<Tab>('recipes');
  const [tokens, setTokens] = useState<Tokens | null>(null);
  const [ready, setReady] = useState(false);
  const [recipes, setRecipes] = useState<Recipe[]>([]);
  const [favorites, setFavorites] = useState<Recipe[]>([]);
  const [shopping, setShopping] = useState<Shopping | null>(null);
  const [orderPage, setOrderPage] = useState<'new' | 'history' | null>(null);
  const [priceComparisonOpen, setPriceComparisonOpen] = useState(false);
  const [query, setQuery] = useState('');
  const [filter, setFilter] = useState<Filter>('Все');
  const [cursor, setCursor] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);
  const [busy, setBusy] = useState(false);
  const busyRef = useRef(false);
  const sequence = useRef(0);
  const [notice, setNotice] = useState<{
    message: string;
    error: boolean;
  } | null>(null);
  const [detail, setDetail] = useState<Recipe | null>(null);
  const [editor, setEditor] = useState<Recipe | 'new' | null>(null);
  const [auth, setAuth] = useState(false);
  const [manual, setManual] = useState(false);
  const user = tokens?.user;
  const notify = useCallback(
    (message: string, error = false) => setNotice({ message, error }),
    [],
  );
  useEffect(() => {
    if (!notice || notice.error) {
      return;
    }
    const t = setTimeout(() => setNotice(null), 4000);
    return () => clearTimeout(t);
  }, [notice]);
  useEffect(() => {
    const stop = observeSession(value => {
      setTokens(value);
      if (!value) {
        setFavorites([]);
        setShopping(null);
      }
    });
    restoreSession()
      .catch(() =>
        notify('Не удалось восстановить вход. Войдите заново.', true),
      )
      .finally(() => setReady(true));
    return stop;
  }, [notify]);
  const loadPersonal = useCallback(async () => {
    const actor = currentSession()?.user.id;
    if (!actor) {
      return;
    }
    const [f, list] = await Promise.all([
      request<{ items: Recipe[] }>('/favorites'),
      request<Shopping>('/shopping'),
    ]);
    if (currentSession()?.user.id === actor) {
      setFavorites(f.items);
      setShopping(list);
    }
  }, []);
  const loadCatalog = useCallback(
    async (after?: string) => {
      const seq = ++sequence.current;
      setLoading(true);
      const params = [`limit=20`, `query=${encodeURIComponent(query.trim())}`];
      if (filter === 'Завтрак') {
        params.push('tag=' + encodeURIComponent('завтрак'));
      }
      if (filter === 'До 20 мин') {
        params.push('maxTime=20');
      }
      if (filter === 'Мои') {
        params.push('mine=true');
      }
      if (after) {
        params.push('cursor=' + after);
      }
      try {
        const data = await request<{
          items: Recipe[];
          nextCursor: string | null;
        }>('/recipes?' + params.join('&'));
        if (seq === sequence.current) {
          setRecipes(old =>
            after
              ? [
                  ...old,
                  ...data.items.filter(r => !old.some(o => o.id === r.id)),
                ]
              : data.items,
          );
          setCursor(data.nextCursor);
        }
      } catch (e) {
        if (seq === sequence.current) {
          notify((e as Error).message, true);
        }
      } finally {
        if (seq === sequence.current) {
          setLoading(false);
        }
      }
    },
    [filter, query, notify],
  );
  useEffect(() => {
    if (!ready) {
      return;
    }
    const t = setTimeout(() => {
      loadCatalog();
    }, 300);
    return () => clearTimeout(t);
  }, [loadCatalog, ready, user?.id]);
  useEffect(() => {
    if (ready && user) {
      loadPersonal().catch(e => notify(e.message, true));
    }
  }, [ready, user, loadPersonal, notify]);
  useEffect(() => {
    const sub = BackHandler.addEventListener('hardwareBackPress', () => {
      if (tab !== 'recipes') {
        setTab('recipes');
        return true;
      }
      return false;
    });
    return () => sub.remove();
  }, [tab]);
  async function perform(action: () => Promise<void>) {
    if (busyRef.current) {
      return;
    }
    busyRef.current = true;
    setBusy(true);
    setNotice(null);
    try {
      await action();
    } catch (e) {
      notify((e as Error).message || 'Не удалось выполнить действие.', true);
    } finally {
      busyRef.current = false;
      setBusy(false);
    }
  }
  function requireLogin(action: () => void) {
    if (user) {
      action();
    } else {
      setDetail(null);
      setAuth(true);
    }
  }
  function selectTab(id: Tab) {
    setTab(id);
    setNotice(null);
    if ((id === 'favorites' || id === 'shopping') && user) {
      perform(loadPersonal);
    }
  }
  async function toggleFavorite(recipe: Recipe) {
    if (!user) {
      setDetail(null);
      setAuth(true);
      return;
    }
    const exists = favorites.some(r => r.id === recipe.id);
    await request(`/favorites/${recipe.id}`, exists ? 'DELETE' : 'PUT');
    await loadPersonal();
    notify(
      exists ? 'Рецепт убран из избранного.' : 'Рецепт сохранён в избранное.',
    );
  }
  function recipeCards(items: Recipe[]) {
    return (
      <View style={s.grid}>
        {items.map(r => (
          <Pressable
            accessibilityRole="button"
            accessibilityLabel={`Открыть ${r.title}`}
            key={r.id}
            style={s.card}
            onPress={() =>
              perform(async () =>
                setDetail(await request<Recipe>('/recipes/' + r.id)),
              )
            }
          >
            <Art recipe={r} />
            <View style={s.cardInfo}>
              <Text style={s.cardTitle} numberOfLines={2}>
                {r.title}
              </Text>
              <Text style={s.cardMeta}>
                {r.cookTimeMin} мин · {difficulty[r.difficulty] || 'Просто'}
              </Text>
              {r.authorId === user?.id && (
                <Text style={s.cardMeta}>Мой рецепт</Text>
              )}
            </View>
            <Pressable
              accessibilityRole="button"
              accessibilityLabel={`${
                favorites.some(f => f.id === r.id) ? 'Убрать' : 'Сохранить'
              } ${r.title}`}
              onPress={e => {
                e.stopPropagation();
                perform(() => toggleFavorite(r));
              }}
              style={s.heart}
            >
              <Text style={s.heartText}>
                {favorites.some(f => f.id === r.id) ? '♥' : '♡'}
              </Text>
            </Pressable>
          </Pressable>
        ))}
      </View>
    );
  }
  const shoppingCount = shopping?.items.filter(i => !i.checked).length || 0;
  const sharedNotice = notice && (
    <Notice {...notice} dismiss={() => setNotice(null)} />
  );
  return (
    <SafeAreaView style={s.screen}>
      <StatusBar barStyle="dark-content" />
      <View style={s.header}>
        <Text style={s.brand}>
          recipe<Text style={s.brandAccent}>finder.</Text>
        </Text>
        <Pressable
          accessibilityRole="button"
          onPress={() => selectTab('profile')}
        >
          <Text style={s.link}>
            {user ? user.displayName.split(' ')[0] : 'Войти'} ◉
          </Text>
        </Pressable>
      </View>
      {!detail && !editor && !auth && !manual && sharedNotice}
      {busy && <ActivityIndicator color={C.olive} size="small" />}
      {!ready ? (
        <View style={s.empty}>
          <ActivityIndicator color={C.olive} />
        </View>
      ) : (
        <View style={s.body}>
          {tab === 'recipes' && (
            <ScrollView
              contentContainerStyle={s.content}
              keyboardShouldPersistTaps="handled"
              refreshControl={
                <RefreshControl
                  refreshing={loading}
                  onRefresh={() => loadCatalog()}
                  tintColor={C.olive}
                />
              }
            >
              <Text style={s.eyebrow}>ВАША КУЛИНАРНАЯ КНИГА</Text>
              <Text style={s.title}>Что приготовим{'\n'}сегодня?</Text>
              <Text style={s.muted}>
                Простые идеи. Любимые вкусы. Всё под рукой.
              </Text>
              <View style={s.search}>
                <Text style={s.searchIcon}>⌕</Text>
                <TextInput
                  accessibilityLabel="Поиск рецептов"
                  placeholder="Найти рецепт…"
                  placeholderTextColor={C.muted}
                  value={query}
                  onChangeText={setQuery}
                  style={s.searchInput}
                  returnKeyType="search"
                  onSubmitEditing={() => loadCatalog()}
                />
                {!!query && (
                  <Pressable
                    accessibilityRole="button"
                    accessibilityLabel="Очистить поиск"
                    onPress={() => setQuery('')}
                  >
                    <Text style={s.link}>×</Text>
                  </Pressable>
                )}
              </View>
              <ScrollView
                horizontal
                showsHorizontalScrollIndicator={false}
                contentContainerStyle={s.chips}
              >
                {(['Все', 'Завтрак', 'До 20 мин', 'Мои'] as Filter[]).map(f => (
                  <Pressable
                    accessibilityRole="button"
                    key={f}
                    onPress={() =>
                      f === 'Мои'
                        ? requireLogin(() => setFilter(f))
                        : setFilter(f)
                    }
                    style={[s.chip, filter === f && s.chipOn]}
                  >
                    <Text style={[s.chipText, filter === f && s.chipTextOn]}>
                      {f}
                    </Text>
                  </Pressable>
                ))}
              </ScrollView>
              <View style={s.between}>
                <Text style={s.h2}>
                  {filter === 'Мои'
                    ? 'Мои рецепты'
                    : query
                    ? 'Результаты поиска'
                    : 'Вдохновение на каждый день'}
                </Text>
              </View>
              <Pressable
                accessibilityRole="button"
                onPress={() => requireLogin(() => setEditor('new'))}
              >
                <Text style={s.link}>＋ Добавить свой рецепт</Text>
              </Pressable>
              <View style={s.tinySpace} />
              {recipes.length
                ? recipeCards(recipes)
                : !loading && (
                    <Empty
                      icon="⌕"
                      title="Ничего не нашлось"
                      text="Попробуйте другое название или измените фильтр."
                      action={
                        <Button
                          title="Сбросить фильтры"
                          secondary
                          onPress={() => {
                            setQuery('');
                            setFilter('Все');
                            loadCatalog();
                          }}
                        />
                      }
                    />
                  )}
              {!!cursor && (
                <>
                  <View style={s.space} />
                  <Button
                    title="Ещё рецепты"
                    secondary
                    disabled={loading}
                    onPress={() => loadCatalog(cursor)}
                  />
                </>
              )}
              <View style={s.space} />
              <Text style={s.muted}>
                Сохраняйте то, что хочется приготовить снова.
              </Text>
            </ScrollView>
          )}
          {tab === 'favorites' && (
            <ScrollView
              contentContainerStyle={s.content}
              refreshControl={
                <RefreshControl
                  refreshing={busy}
                  onRefresh={() => perform(loadPersonal)}
                />
              }
            >
              <Text style={s.eyebrow}>ЛИЧНАЯ КОЛЛЕКЦИЯ</Text>
              <Text style={s.title}>Любимые{'\n'}рецепты</Text>
              <Text style={s.muted}>
                Ваши находки, к которым приятно возвращаться.
              </Text>
              <View style={s.space} />
              {!user ? (
                <Empty
                  icon="♡"
                  title="Соберите свою коллекцию"
                  text="Войдите, чтобы избранное сохранялось в вашем аккаунте."
                  action={
                    <Button
                      title="Войти или зарегистрироваться"
                      onPress={() => setAuth(true)}
                    />
                  }
                />
              ) : favorites.length ? (
                recipeCards(favorites)
              ) : (
                <Empty
                  icon="♡"
                  title="Здесь будут любимые блюда"
                  text="Нажмите на сердечко у рецепта в каталоге."
                  action={
                    <Button
                      title="Выбрать рецепт"
                      secondary
                      onPress={() => selectTab('recipes')}
                    />
                  }
                />
              )}
            </ScrollView>
          )}
          {tab === 'shopping' && (
            <ScrollView
              contentContainerStyle={s.content}
              refreshControl={
                <RefreshControl
                  refreshing={busy}
                  onRefresh={() => perform(loadPersonal)}
                />
              }
            >
              <Text style={s.eyebrow}>НИЧЕГО НЕ ЗАБЫТЬ</Text>
              <Text style={s.title}>Список{'\n'}покупок</Text>
              <Text style={s.muted}>
                {user
                  ? `Осталось купить: ${shoppingCount}`
                  : 'Ингредиенты для ваших кулинарных планов.'}
              </Text>
              <View style={s.space} />
              {!user ? (
                <Empty
                  icon="✓"
                  title="Покупки под рукой"
                  text="Войдите, чтобы сохранять список и отмечать купленные продукты."
                  action={
                    <Button
                      title="Войти в аккаунт"
                      onPress={() => setAuth(true)}
                    />
                  }
                />
              ) : (
                <>
                  {shoppingCount > 0 && (
                    <>
                      <Button
                        title="Заказать продукты"
                        onPress={() => setOrderPage('new')}
                      />
                      <View style={s.tinySpace} />
                      <Button
                        title="Сравнить цены"
                        secondary
                        onPress={() => setPriceComparisonOpen(true)}
                      />
                      <View style={s.tinySpace} />
                    </>
                  )}
                  <Button
                    title="Мои заказы"
                    secondary
                    onPress={() => setOrderPage('history')}
                  />
                  <View style={s.tinySpace} />
                  <Button
                    title="＋ Добавить продукт"
                    secondary
                    disabled={busy}
                    onPress={() => setManual(true)}
                  />
                  <View style={s.tinySpace} />
                  {!shopping?.items.length ? (
                    <Empty
                      icon="✓"
                      title="Пока ничего не нужно"
                      text="Добавьте продукты вручную или откройте рецепт и нажмите «В список покупок»."
                    />
                  ) : (
                    shopping.items.map(item => (
                      <View style={s.shoppingRow} key={item.id}>
                        <Pressable
                          accessibilityRole="checkbox"
                          accessibilityState={{ checked: item.checked }}
                          accessibilityLabel={`${
                            item.checked ? 'Не куплено' : 'Куплено'
                          }: ${item.name}`}
                          onPress={() =>
                            perform(async () => {
                              setShopping(
                                await request<Shopping>(
                                  `/shopping/items/${item.id}`,
                                  'PATCH',
                                  { checked: !item.checked },
                                ),
                              );
                            })
                          }
                          style={[s.check, item.checked && s.checked]}
                        >
                          <Text style={s.checkText}>
                            {item.checked ? '✓' : ''}
                          </Text>
                        </Pressable>
                        <View style={s.flex}>
                          <Text style={[s.text, item.checked && s.strike]}>
                            {item.name}
                          </Text>
                          <Text style={s.muted}>
                            {item.amount} {units[item.unit] || item.unit}
                          </Text>
                        </View>
                        <Pressable
                          accessibilityRole="button"
                          accessibilityLabel={`Удалить ${item.name}`}
                          onPress={() =>
                            perform(async () => {
                              setShopping(
                                await request<Shopping>(
                                  `/shopping/items/${item.id}`,
                                  'DELETE',
                                ),
                              );
                            })
                          }
                        >
                          <Text style={s.link}>×</Text>
                        </Pressable>
                      </View>
                    ))
                  )}
                  {!!shopping?.items.some(i => i.checked) && (
                    <Pressable
                      accessibilityRole="button"
                      onPress={() =>
                        perform(async () => {
                          setShopping(
                            await request<Shopping>(
                              '/shopping/checked',
                              'DELETE',
                            ),
                          );
                        })
                      }
                    >
                      <Text style={s.link}>Убрать купленное</Text>
                    </Pressable>
                  )}
                </>
              )}
            </ScrollView>
          )}
          {tab === 'profile' && (
            <ScrollView contentContainerStyle={s.content}>
              <Text style={s.eyebrow}>ВАШЕ ПРОСТРАНСТВО</Text>
              <Text style={s.title}>Профиль</Text>
              <View style={s.tinySpace} />
              {user ? (
                <>
                  <View style={s.avatar}>
                    <Text style={s.avatarText}>
                      {user.displayName[0]?.toUpperCase()}
                    </Text>
                  </View>
                  <Text style={s.h2}>{user.displayName}</Text>
                  <Text style={s.muted}>@{user.login}</Text>
                  <View style={s.stats}>
                    <View style={s.stat}>
                      <Text style={s.statValue}>{favorites.length}</Text>
                      <Text style={s.muted}>в избранном</Text>
                    </View>
                    <View style={s.stat}>
                      <Text style={s.statValue}>{shoppingCount}</Text>
                      <Text style={s.muted}>нужно купить</Text>
                    </View>
                  </View>
                  <View style={s.panel}>
                    <Text style={s.label}>ПОЧТА</Text>
                    <Text style={s.text}>{user.email}</Text>
                  </View>
                  <Button
                    title="Мои рецепты"
                    secondary
                    onPress={() => {
                      setFilter('Мои');
                      setTab('recipes');
                    }}
                  />
                  <View style={s.tinySpace} />
                  <Button
                    title="＋ Создать рецепт"
                    onPress={() => setEditor('new')}
                  />
                  <View style={s.space} />
                  <Pressable
                    accessibilityRole="button"
                    disabled={busy}
                    onPress={() =>
                      perform(async () => {
                        await request('/auth/logout', 'POST');
                        await setSession(null);
                        setFilter('Все');
                        notify('Вы вышли из аккаунта.');
                      })
                    }
                  >
                    <Text style={[s.link, s.danger]}>Выйти из аккаунта</Text>
                  </Pressable>
                </>
              ) : (
                <>
                  <View style={s.panel}>
                    <Text style={s.h2}>Ваша книга вкусов</Text>
                    <Text style={s.text}>
                      Сохраняйте рецепты, делитесь своими идеями и собирайте
                      покупки в одном месте.
                    </Text>
                    <View style={s.space} />
                    <Button
                      title="Войти или создать аккаунт"
                      onPress={() => setAuth(true)}
                    />
                  </View>
                  <Text style={s.muted}>
                    Каталог доступен без регистрации. Личные разделы привязаны к
                    вашему аккаунту.
                  </Text>
                </>
              )}
            </ScrollView>
          )}
        </View>
      )}
      <View style={s.nav}>
        {tabs.map(t => (
          <Pressable
            accessibilityRole="tab"
            accessibilityState={{ selected: tab === t.id }}
            accessibilityLabel={t.label}
            key={t.id}
            style={s.navItem}
            onPress={() => selectTab(t.id)}
          >
            <Text style={[s.navIcon, tab === t.id && s.navIconOn]}>
              {t.icon}
            </Text>
            <Text style={[s.navText, tab === t.id && s.navTextOn]}>
              {t.label}
            </Text>
          </Pressable>
        ))}
      </View>
      <Modal
        visible={!!detail}
        animationType="slide"
        onRequestClose={() => setDetail(null)}
      >
        <SafeAreaView style={s.screen}>
          <View style={s.modalBar}>
            <Pressable
              accessibilityRole="button"
              onPress={() => setDetail(null)}
            >
              <Text style={s.link}>‹ Назад</Text>
            </Pressable>
            <Text style={s.modalTitle}>Карточка рецепта</Text>
            <View />
          </View>
          {sharedNotice}
          {detail && (
            <ScrollView contentContainerStyle={s.content}>
              <Art recipe={detail} big />
              <Text style={s.eyebrow}>
                {detail.tags.join(' · ').toUpperCase() || 'ДОМАШНЯЯ КУХНЯ'}
              </Text>
              <Text style={s.title}>{detail.title}</Text>
              <View style={s.row}>
                <View style={s.badge}>
                  <Text style={s.badgeText}>{detail.cookTimeMin} мин</Text>
                </View>
                <View style={s.badge}>
                  <Text style={s.badgeText}>Порций: {detail.servings}</Text>
                </View>
                <View style={s.badge}>
                  <Text style={s.badgeText}>
                    {difficulty[detail.difficulty]}
                  </Text>
                </View>
              </View>
              <View style={s.space} />
              <Button
                title={
                  favorites.some(r => r.id === detail.id)
                    ? '♥ В избранном'
                    : '♡ Сохранить рецепт'
                }
                secondary
                disabled={busy}
                onPress={() => perform(() => toggleFavorite(detail))}
              />
              <View style={s.space} />
              <Text style={s.h2}>Ингредиенты</Text>
              {detail.ingredients.map((i, index) => (
                <View style={s.ingredient} key={index}>
                  <Text style={s.ingredientName}>{i.name}</Text>
                  <Text style={s.ingredientCount}>
                    {i.unit === 'to_taste'
                      ? 'по вкусу'
                      : `${i.amount} ${units[i.unit] || i.unit}`}
                  </Text>
                </View>
              ))}
              <View style={s.space} />
              <Button
                title="＋ В список покупок"
                disabled={busy}
                onPress={() =>
                  requireLogin(() =>
                    perform(async () => {
                      setShopping(
                        await request<Shopping>(
                          `/shopping/from-recipe/${detail.id}`,
                          'POST',
                        ),
                      );
                      notify('Ингредиенты добавлены в покупки.');
                    }),
                  )
                }
              />
              <View style={s.space} />
              <Text style={s.h2}>Как приготовить</Text>
              {detail.steps.map((step, index) => (
                <View key={index} style={s.step}>
                  <View style={s.stepNumber}>
                    <Text style={s.stepNumberText}>{index + 1}</Text>
                  </View>
                  <Text style={[s.text, s.flex]}>{step}</Text>
                </View>
              ))}
              {detail.authorId === user?.id && (
                <>
                  <Button
                    title="Редактировать рецепт"
                    secondary
                    disabled={busy}
                    onPress={() => {
                      setEditor(detail);
                      setDetail(null);
                    }}
                  />
                  <View style={s.tinySpace} />
                  <Pressable
                    accessibilityRole="button"
                    onPress={() =>
                      Alert.alert(
                        'Удалить рецепт?',
                        'Он исчезнет из каталога и избранного.',
                        [
                          { text: 'Отмена', style: 'cancel' },
                          {
                            text: 'Удалить',
                            style: 'destructive',
                            onPress: () =>
                              perform(async () => {
                                await request(
                                  '/recipes/' + detail.id,
                                  'DELETE',
                                );
                                setDetail(null);
                                await loadCatalog();
                                await loadPersonal();
                                notify('Рецепт удалён.');
                              }),
                          },
                        ],
                      )
                    }
                  >
                    <Text style={[s.link, s.danger]}>Удалить мой рецепт</Text>
                  </Pressable>
                </>
              )}
            </ScrollView>
          )}
        </SafeAreaView>
      </Modal>
      <Modal
        visible={auth}
        animationType="slide"
        onRequestClose={() => {
          if (!busy) {
            setAuth(false);
          }
        }}
      >
        <SafeAreaView style={s.screen}>
          <AuthForm
            busy={busy}
            notice={sharedNotice}
            onClose={() => {
              if (!busy) {
                setAuth(false);
              }
            }}
            onSubmit={(register, fields) =>
              perform(async () => {
                const next = await request<Tokens>(
                  register ? '/auth/register' : '/auth/login',
                  'POST',
                  fields,
                );
                await setSession(next);
                setAuth(false);
                notify(
                  register
                    ? 'Аккаунт создан. Добро пожаловать!'
                    : 'С возвращением!',
                );
              })
            }
          />
        </SafeAreaView>
      </Modal>
      <Modal
        visible={!!editor}
        animationType="slide"
        onRequestClose={() => {
          if (!busy) {
            setEditor(null);
          }
        }}
      >
        <SafeAreaView style={s.screen}>
          {editor && (
            <Editor
              key={editor === 'new' ? 'new' : editor.id}
              value={editor === 'new' ? null : editor}
              busy={busy}
              notice={sharedNotice}
              onClose={() => {
                if (!busy) {
                  setEditor(null);
                }
              }}
              upload={async () => {
                const photo = await pickPhoto();
                if (!photo) {
                  return null;
                }
                const form = new FormData();
                form.append('photo', photo as unknown as Blob);
                return (await request<{ id: string }>('/photos', 'POST', form))
                  .id;
              }}
              onError={message => notify(message, true)}
              onSave={value =>
                perform(async () => {
                  const old = editor === 'new' ? null : editor;
                  const saved = await request<Recipe>(
                    old ? '/recipes/' + old.id : '/recipes',
                    old ? 'PUT' : 'POST',
                    value,
                  );
                  setEditor(null);
                  setDetail(saved);
                  await loadCatalog();
                  await loadPersonal();
                  notify('Рецепт сохранён.');
                })
              }
            />
          )}
        </SafeAreaView>
      </Modal>
      <Modal
        visible={manual}
        animationType="slide"
        onRequestClose={() => {
          if (!busy) {
            setManual(false);
          }
        }}
      >
        <SafeAreaView style={s.screen}>
          <ManualItem
            busy={busy}
            notice={sharedNotice}
            onClose={() => setManual(false)}
            onSave={value =>
              perform(async () => {
                setShopping(
                  await request<Shopping>('/shopping/items', 'POST', value),
                );
                setManual(false);
                notify('Продукт добавлен.');
              })
            }
          />
        </SafeAreaView>
      </Modal>
      {user && orderPage && (
        <OrderScreen
          page={orderPage}
          shopping={shopping}
          customer={user.displayName}
          onClose={() => setOrderPage(null)}
        />
      )}
      {user && priceComparisonOpen && (
        <PriceComparisonScreen onClose={() => setPriceComparisonOpen(false)} />
      )}
    </SafeAreaView>
  );
}

function AuthForm({
  busy,
  notice,
  onClose,
  onSubmit,
}: {
  busy: boolean;
  notice: React.ReactNode;
  onClose: () => void;
  onSubmit: (register: boolean, fields: object) => void;
}) {
  const [register, setRegister] = useState(false);
  const [login, setLogin] = useState('');
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [name, setName] = useState('');
  return (
    <KeyboardAvoidingView
      style={s.flex}
      behavior={Platform.OS === 'ios' ? 'padding' : undefined}
    >
      <View style={s.modalBar}>
        <Pressable accessibilityRole="button" onPress={onClose}>
          <Text style={s.link}>‹ Назад</Text>
        </Pressable>
        <Text style={s.modalTitle}>Ваш аккаунт</Text>
        <View />
      </View>
      {notice}
      <ScrollView
        contentContainerStyle={s.content}
        keyboardShouldPersistTaps="handled"
      >
        <View style={s.space} />
        <Text style={s.eyebrow}>RECIPEFINDER</Text>
        <Text style={s.title}>
          {register
            ? 'Начнём вашу\nкулинарную историю'
            : 'Рады видеть\nвас снова'}
        </Text>
        <Text style={s.muted}>
          {register
            ? 'Один аккаунт для рецептов, избранного и покупок.'
            : 'Войдите по логину или почте.'}
        </Text>
        <View style={s.space} />
        <Field
          label={register ? 'Логин' : 'Логин или почта'}
          value={login}
          onChangeText={setLogin}
          autoCapitalize="none"
          placeholder={
            register ? 'Например, homechef' : 'homechef или name@example.com'
          }
          maxLength={register ? 32 : 254}
        />
        {register && (
          <>
            <Field
              label="Почта"
              value={email}
              onChangeText={setEmail}
              keyboardType="email-address"
              autoCapitalize="none"
              placeholder="name@example.com"
              maxLength={254}
            />
            <Field
              label="Как вас называть"
              value={name}
              onChangeText={setName}
              placeholder="Имя (необязательно)"
              maxLength={80}
            />
          </>
        )}
        <Field
          label="Пароль"
          value={password}
          onChangeText={setPassword}
          secureTextEntry
          autoCapitalize="none"
          placeholder={register ? 'Не менее 8 символов' : 'Ваш пароль'}
          maxLength={128}
        />
        <View style={s.tinySpace} />
        <Button
          title={busy ? 'Подождите…' : register ? 'Создать аккаунт' : 'Войти'}
          disabled={
            busy || !login.trim() || !password || (register && !email.trim())
          }
          onPress={() =>
            onSubmit(
              register,
              register
                ? { login, email, password, displayName: name }
                : { identity: login, password },
            )
          }
        />
        <View style={s.space} />
        <Pressable
          accessibilityRole="button"
          disabled={busy}
          onPress={() => {
            setRegister(!register);
            setPassword('');
          }}
        >
          <Text style={s.link}>
            {register
              ? 'Уже есть аккаунт? Войти'
              : 'Первый раз здесь? Зарегистрироваться'}
          </Text>
        </Pressable>
      </ScrollView>
    </KeyboardAvoidingView>
  );
}
type RecipePayload = {
  title: string;
  cookTimeMin: number;
  servings: number;
  tags: string[];
  ingredients: ReturnType<typeof parseIngredients>;
  steps: string[];
  photoId: string | null;
  difficulty: string;
  visibility: string;
  version: number;
};
function Editor({
  value,
  busy,
  notice,
  onClose,
  onSave,
  upload,
  onError,
}: {
  value: Recipe | null;
  busy: boolean;
  notice: React.ReactNode;
  onClose: () => void;
  onSave: (v: RecipePayload) => void;
  upload: () => Promise<string | null>;
  onError: (message: string) => void;
}) {
  const [title, setTitle] = useState(value?.title || '');
  const [minutes, setMinutes] = useState(String(value?.cookTimeMin || 20));
  const [servings, setServings] = useState(String(value?.servings || 2));
  const [ingredients, setIngredients] = useState(
    value?.ingredients
      .map(i => `${i.name}; ${i.amount}; ${units[i.unit] || i.unit}`)
      .join('\n') || '',
  );
  const [steps, setSteps] = useState(value?.steps.join('\n') || '');
  const [tagsText, setTagsText] = useState(value?.tags.join(', ') || '');
  const [photoId, setPhotoId] = useState<string | null>(value?.photoId || null);
  const [uploading, setUploading] = useState(false);
  const [level, setLevel] = useState(value?.difficulty || 'easy');
  const [visibility, setVisibility] = useState(value?.visibility || 'public');
  function save() {
    try {
      const items = parseIngredients(ingredients);
      const time = Number(minutes);
      const count = Number(servings);
      if (
        !Number.isInteger(time) ||
        !Number.isInteger(count) ||
        !title.trim() ||
        !items.length ||
        !steps.trim()
      ) {
        throw new ApiError(
          'Заполните название, целое время, порции, ингредиенты и шаги.',
        );
      }
      onSave({
        title,
        cookTimeMin: time,
        servings: count,
        tags: tagsText
          .split(',')
          .map(t => t.trim())
          .filter(Boolean),
        ingredients: items,
        steps: steps
          .split('\n')
          .map(t => t.trim())
          .filter(Boolean),
        photoId,
        difficulty: level,
        visibility,
        version: value?.version || 1,
      });
    } catch (e) {
      onError((e as Error).message);
    }
  }
  return (
    <View style={s.flex}>
      <View style={s.modalBar}>
        <Pressable
          accessibilityRole="button"
          disabled={busy || uploading}
          onPress={onClose}
        >
          <Text style={s.link}>‹ Назад</Text>
        </Pressable>
        <Text style={s.modalTitle}>
          {value ? 'Изменить рецепт' : 'Новый рецепт'}
        </Text>
        <View />
      </View>
      {notice}
      <ScrollView
        keyboardShouldPersistTaps="handled"
        contentContainerStyle={s.content}
      >
        <Text style={s.eyebrow}>ВАША ИДЕЯ</Text>
        <Text style={s.h2}>Поделитесь вкусным</Text>
        <Field
          label="Название рецепта"
          value={title}
          onChangeText={setTitle}
          maxLength={160}
          placeholder="Например, семейная шарлотка"
        />
        {photoId && (
          <Art recipe={{ ...(value || {}), title, photoId } as Recipe} />
        )}
        <View style={s.tinySpace} />
        <Button
          title={
            uploading
              ? 'Загружаем…'
              : photoId
              ? 'Заменить фотографию'
              : '＋ Загрузить фотографию'
          }
          secondary
          disabled={busy || uploading}
          onPress={async () => {
            setUploading(true);
            try {
              const id = await upload();
              if (id) {
                setPhotoId(id);
              }
            } catch (e) {
              onError((e as Error).message);
            } finally {
              setUploading(false);
            }
          }}
        />
        {photoId && (
          <Pressable
            accessibilityRole="button"
            onPress={() => setPhotoId(null)}
          >
            <Text style={s.link}>Убрать фото из рецепта</Text>
          </Pressable>
        )}
        <Text style={s.muted}>Файл JPEG, PNG или WebP до 5 МБ.</Text>
        <View style={s.space} />
        <View style={s.row}>
          <View style={s.flex}>
            <Field
              label="Время, минут"
              value={minutes}
              onChangeText={setMinutes}
              keyboardType="number-pad"
              maxLength={4}
            />
          </View>
          <View style={s.flex}>
            <Field
              label="Порции"
              value={servings}
              onChangeText={setServings}
              keyboardType="number-pad"
              maxLength={3}
            />
          </View>
        </View>
        <Field
          label="Ингредиенты: один продукт на строку"
          value={ingredients}
          onChangeText={setIngredients}
          multiline
          placeholder={'Мука; 200; г\nЯйцо; 2; шт\nМолоко; 100; мл'}
        />
        <Text style={s.muted}>
          Название; количество; единица. Единицы: г, кг, мл, л, шт, tsp, tbsp,
          to_taste.
        </Text>
        <View style={s.tinySpace} />
        <Field
          label="Шаги: каждый с новой строки"
          value={steps}
          onChangeText={setSteps}
          multiline
          placeholder={
            'Подготовьте ингредиенты.\nСмешайте и готовьте до готовности.'
          }
        />
        <Field
          label="Теги через запятую"
          value={tagsText}
          onChangeText={setTagsText}
          placeholder="завтрак, выпечка"
          maxLength={500}
        />
        <Text style={s.label}>Сложность</Text>
        <View style={s.row}>
          {Object.entries(difficulty).map(([id, text]) => (
            <Pressable
              key={id}
              accessibilityRole="button"
              onPress={() => setLevel(id)}
              style={[s.chip, level === id && s.chipOn]}
            >
              <Text style={[s.chipText, level === id && s.chipTextOn]}>
                {text}
              </Text>
            </Pressable>
          ))}
        </View>
        <View style={s.space} />
        <Text style={s.label}>Кто видит рецепт</Text>
        <View style={s.row}>
          {[
            ['public', 'Все'],
            ['private', 'Только я'],
          ].map(([id, text]) => (
            <Pressable
              accessibilityRole="button"
              key={id}
              onPress={() => setVisibility(id)}
              style={[s.chip, visibility === id && s.chipOn]}
            >
              <Text style={[s.chipText, visibility === id && s.chipTextOn]}>
                {text}
              </Text>
            </Pressable>
          ))}
        </View>
        <View style={s.space} />
        <Button
          title={busy ? 'Сохраняем…' : 'Сохранить рецепт'}
          disabled={busy || uploading}
          onPress={save}
        />
      </ScrollView>
    </View>
  );
}
function ManualItem({
  busy,
  notice,
  onClose,
  onSave,
}: {
  busy: boolean;
  notice: React.ReactNode;
  onClose: () => void;
  onSave: (v: { name: string; amount: number; unit: string }) => void;
}) {
  const [name, setName] = useState('');
  const [amount, setAmount] = useState('1');
  const [unit, setUnit] = useState('pc');
  return (
    <View style={s.flex}>
      <View style={s.modalBar}>
        <Pressable accessibilityRole="button" disabled={busy} onPress={onClose}>
          <Text style={s.link}>‹ Назад</Text>
        </Pressable>
        <Text style={s.modalTitle}>Добавить продукт</Text>
        <View />
      </View>
      {notice}
      <ScrollView
        contentContainerStyle={s.content}
        keyboardShouldPersistTaps="handled"
      >
        <Field
          label="Название продукта"
          value={name}
          onChangeText={setName}
          placeholder="Например, яблоки"
          maxLength={120}
        />
        <Field
          label="Количество"
          value={amount}
          onChangeText={setAmount}
          keyboardType="decimal-pad"
          maxLength={10}
        />
        <Text style={s.label}>Единица</Text>
        <ScrollView horizontal contentContainerStyle={s.chips}>
          {Object.entries(units).map(([id, text]) => (
            <Pressable
              accessibilityRole="button"
              key={id}
              onPress={() => setUnit(id)}
              style={[s.chip, unit === id && s.chipOn]}
            >
              <Text style={[s.chipText, unit === id && s.chipTextOn]}>
                {text}
              </Text>
            </Pressable>
          ))}
        </ScrollView>
        <Button
          title="Добавить в покупки"
          disabled={
            busy ||
            !name.trim() ||
            !amount.trim() ||
            !Number.isFinite(Number(amount.replace(',', '.')))
          }
          onPress={() =>
            onSave({ name, amount: Number(amount.replace(',', '.')), unit })
          }
        />
      </ScrollView>
    </View>
  );
}
