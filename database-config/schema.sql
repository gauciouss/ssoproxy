-- SQLBook: Code
-- Reverse Proxy 設定資料表（SQL Server / MSSQL）
CREATE TABLE dbo.proxy_cluster (
    cluster_id NVARCHAR(128) NOT NULL PRIMARY KEY, -- 叢集代碼（主鍵）
    cluster_name NVARCHAR(128) NULL, -- 叢集顯示名稱
    is_enabled BIT NOT NULL CONSTRAINT DF_proxy_cluster_is_enabled DEFAULT (1), -- 是否啟用（1=啟用、0=停用）
    created_at DATETIME2 NOT NULL CONSTRAINT DF_proxy_cluster_created_at DEFAULT (SYSUTCDATETIME()), -- 建立時間（UTC）
    updated_at DATETIME2 NOT NULL CONSTRAINT DF_proxy_cluster_updated_at DEFAULT (SYSUTCDATETIME()) -- 最後更新時間（UTC）
);

CREATE TABLE dbo.proxy_destination (
    destination_id INT IDENTITY(1, 1) NOT NULL PRIMARY KEY, -- 目標流水號（自動遞增主鍵）
    cluster_id NVARCHAR(128) NOT NULL, -- 所屬叢集代碼
    destination_name NVARCHAR(128) NOT NULL, -- 目標節點名稱
    destination_address NVARCHAR(500) NOT NULL, -- 後端目標網址
    is_enabled BIT NOT NULL CONSTRAINT DF_proxy_destination_is_enabled DEFAULT (1), -- 是否啟用（1=啟用、0=停用）
    created_at DATETIME2 NOT NULL CONSTRAINT DF_proxy_destination_created_at DEFAULT (SYSUTCDATETIME()), -- 建立時間（UTC）
    updated_at DATETIME2 NOT NULL CONSTRAINT DF_proxy_destination_updated_at DEFAULT (SYSUTCDATETIME()), -- 最後更新時間（UTC）
    CONSTRAINT FK_proxy_destination_cluster FOREIGN KEY (cluster_id) REFERENCES dbo.proxy_cluster (cluster_id)
);

CREATE TABLE dbo.proxy_route (
    route_name NVARCHAR(128) NOT NULL PRIMARY KEY, -- 路由名稱（主鍵）
    cluster_id NVARCHAR(128) NOT NULL, -- 對應叢集代碼
    route_order INT NOT NULL CONSTRAINT DF_proxy_route_order DEFAULT (100), -- 路由優先順序（數值越小越優先）
    match_path NVARCHAR(256) NULL, -- 匹配路徑樣式
    match_hosts NVARCHAR(500) NULL, -- 匹配主機名稱（Host）
    is_enabled BIT NOT NULL CONSTRAINT DF_proxy_route_is_enabled DEFAULT (1), -- 是否啟用（1=啟用、0=停用）
    require_token BIT NOT NULL CONSTRAINT DF_proxy_route_require_token DEFAULT (1), -- 是否需要 Token 才能通過（1=需驗證[預設]、0=免驗證）
    bypass_path_patterns NVARCHAR(MAX) NULL, -- 免驗證路徑樣式清單（Regex，每行一筆，僅 require_token=1 時生效）
    created_at DATETIME2 NOT NULL CONSTRAINT DF_proxy_route_created_at DEFAULT (SYSUTCDATETIME()), -- 建立時間（UTC）
    updated_at DATETIME2 NOT NULL CONSTRAINT DF_proxy_route_updated_at DEFAULT (SYSUTCDATETIME()), -- 最後更新時間（UTC）
    CONSTRAINT FK_proxy_route_cluster FOREIGN KEY (cluster_id) REFERENCES dbo.proxy_cluster (cluster_id)
);

-- 公佈欄資訊
CREATE TABLE dbo.bulletin_board (
    serial_no INT IDENTITY(1, 1) NOT NULL PRIMARY KEY, -- 公告流水號（自動遞增主鍵）
    title NVARCHAR(256) NOT NULL, -- 公告標題
    content NVARCHAR(MAX) NOT NULL, -- 公告內容
    is_enabled BIT NOT NULL CONSTRAINT DF_bulletin_board_is_enabled DEFAULT (1), -- 是否啟用（1=啟用、0=停用）
    starttime datetime NOT NULL, -- 公告上架開始時間
    endtime datetime NOT NULL, -- 公告下架結束時間
    created_at DATETIME2 NOT NULL CONSTRAINT DF_bulletin_board_created_at DEFAULT (SYSUTCDATETIME()), -- 建立時間（UTC）
    updated_at DATETIME2 NOT NULL CONSTRAINT DF_bulletin_board_updated_at DEFAULT (SYSUTCDATETIME()) -- 最後更新時間（UTC）
);

-- 業種主檔
CREATE TABLE dbo.industries (
    industry_id NVARCHAR(128) NOT NULL PRIMARY KEY, -- 業種代碼（主鍵）
    industry_name NVARCHAR(128) NOT NULL, -- 業種名稱
    sort_order INT NOT NULL CONSTRAINT DF_industries_sort_order DEFAULT (100), -- 顯示排序（數值越小越優先）
    is_enabled BIT NOT NULL CONSTRAINT DF_industries_is_enabled DEFAULT (1), -- 是否啟用（1=啟用、0=停用）
    created_at DATETIME2 NOT NULL CONSTRAINT DF_industries_created_at DEFAULT (SYSUTCDATETIME()), -- 建立時間（UTC）
    updated_at DATETIME2 NOT NULL CONSTRAINT DF_industries_updated_at DEFAULT (SYSUTCDATETIME()) -- 最後更新時間（UTC）
);

-- 站停服務業種設定
CREATE TABLE dbo.stop_industry (
    industry_id NVARCHAR(128) NOT NULL PRIMARY KEY, -- 業種代碼（主鍵，關聯 industries.industry_id）
    industry_name NVARCHAR(128) NOT NULL, -- 業種名稱
    is_enabled BIT NOT NULL CONSTRAINT DF_stop_industry_is_enabled DEFAULT (1), -- 是否啟用（1=啟用、0=停用）
    starttime datetime NOT NULL, -- 暫停服務開始時間
    endtime datetime NOT NULL, -- 暫停服務結束時間
    created_at DATETIME2 NOT NULL CONSTRAINT DF_stop_industry_created_at DEFAULT (SYSUTCDATETIME()), -- 建立時間（UTC）
    updated_at DATETIME2 NOT NULL CONSTRAINT DF_stop_industry_updated_at DEFAULT (SYSUTCDATETIME()), -- 最後更新時間（UTC）
    CONSTRAINT FK_stop_industry_industries FOREIGN KEY (industry_id) REFERENCES dbo.industries (industry_id)
);

-- 資料表與欄位中文說明（SQL Server MS_Description）
-- dbo.proxy_cluster
EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'Reverse Proxy 叢集設定表',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'proxy_cluster';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'叢集代碼（主鍵）',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'proxy_cluster',
@level2type = N'COLUMN',
@level2name = N'cluster_id';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'叢集顯示名稱',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'proxy_cluster',
@level2type = N'COLUMN',
@level2name = N'cluster_name';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'是否啟用（1=啟用、0=停用）',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'proxy_cluster',
@level2type = N'COLUMN',
@level2name = N'is_enabled';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'建立時間（UTC）',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'proxy_cluster',
@level2type = N'COLUMN',
@level2name = N'created_at';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'最後更新時間（UTC）',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'proxy_cluster',
@level2type = N'COLUMN',
@level2name = N'updated_at';

-- dbo.proxy_destination
EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'Reverse Proxy 後端目標位址設定表',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'proxy_destination';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'目標流水號（自動遞增主鍵）',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'proxy_destination',
@level2type = N'COLUMN',
@level2name = N'destination_id';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'所屬叢集代碼（關聯 proxy_cluster.cluster_id）',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'proxy_destination',
@level2type = N'COLUMN',
@level2name = N'cluster_id';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'目標節點名稱',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'proxy_destination',
@level2type = N'COLUMN',
@level2name = N'destination_name';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'後端目標網址',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'proxy_destination',
@level2type = N'COLUMN',
@level2name = N'destination_address';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'是否啟用（1=啟用、0=停用）',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'proxy_destination',
@level2type = N'COLUMN',
@level2name = N'is_enabled';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'建立時間（UTC）',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'proxy_destination',
@level2type = N'COLUMN',
@level2name = N'created_at';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'最後更新時間（UTC）',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'proxy_destination',
@level2type = N'COLUMN',
@level2name = N'updated_at';

-- dbo.proxy_route
EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'Reverse Proxy 路由規則設定表',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'proxy_route';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'路由名稱（主鍵）',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'proxy_route',
@level2type = N'COLUMN',
@level2name = N'route_name';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'對應叢集代碼（關聯 proxy_cluster.cluster_id）',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'proxy_route',
@level2type = N'COLUMN',
@level2name = N'cluster_id';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'路由優先順序（數值越小越優先，預設 100）',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'proxy_route',
@level2type = N'COLUMN',
@level2name = N'route_order';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'匹配路徑樣式（例如 /{**catch-all}）',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'proxy_route',
@level2type = N'COLUMN',
@level2name = N'match_path';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'匹配主機名稱（Host）',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'proxy_route',
@level2type = N'COLUMN',
@level2name = N'match_hosts';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'是否啟用（1=啟用、0=停用）',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'proxy_route',
@level2type = N'COLUMN',
@level2name = N'is_enabled';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'是否需要 Token 才能通過（1=需驗證[預設]、0=免驗證）',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'proxy_route',
@level2type = N'COLUMN',
@level2name = N'require_token';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'免驗證路徑樣式清單（Regex，每行一筆，僅 require_token=1 時生效）',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'proxy_route',
@level2type = N'COLUMN',
@level2name = N'bypass_path_patterns';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'建立時間（UTC）',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'proxy_route',
@level2type = N'COLUMN',
@level2name = N'created_at';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'最後更新時間（UTC）',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'proxy_route',
@level2type = N'COLUMN',
@level2name = N'updated_at';

-- dbo.bulletin_board
EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'公佈欄資訊表',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'bulletin_board';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'公告流水號（自動遞增主鍵）',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'bulletin_board',
@level2type = N'COLUMN',
@level2name = N'serial_no';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'公告標題',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'bulletin_board',
@level2type = N'COLUMN',
@level2name = N'title';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'公告內容',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'bulletin_board',
@level2type = N'COLUMN',
@level2name = N'content';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'是否啟用（1=啟用、0=停用）',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'bulletin_board',
@level2type = N'COLUMN',
@level2name = N'is_enabled';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'公告上架開始時間',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'bulletin_board',
@level2type = N'COLUMN',
@level2name = N'starttime';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'公告下架結束時間',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'bulletin_board',
@level2type = N'COLUMN',
@level2name = N'endtime';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'建立時間（UTC）',
@level0type = N'SC  HEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'bulletin_board',
@level2type = N'COLUMN',
@level2name = N'created_at';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'最後更新時間（UTC）',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'bulletin_board',
@level2type = N'COLUMN',
@level2name = N'updated_at';

-- dbo.industries
EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'業種主檔資料表',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'industries';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'業種代碼（主鍵）',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'industries',
@level2type = N'COLUMN',
@level2name = N'industry_id';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'業種名稱',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'industries',
@level2type = N'COLUMN',
@level2name = N'industry_name';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'顯示排序（數值越小越優先，預設 100）',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'industries',
@level2type = N'COLUMN',
@level2name = N'sort_order';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'是否啟用（1=啟用、0=停用）',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'industries',
@level2type = N'COLUMN',
@level2name = N'is_enabled';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'建立時間（UTC）',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'industries',
@level2type = N'COLUMN',
@level2name = N'created_at';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'最後更新時間（UTC）',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'industries',
@level2type = N'COLUMN',
@level2name = N'updated_at';

-- dbo.stop_industry
EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'暫停服務業種設定表',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'stop_industry';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'業種代碼（主鍵，關聯 industries.industry_id）',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'stop_industry',
@level2type = N'COLUMN',
@level2name = N'industry_id';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'業種名稱',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'stop_industry',
@level2type = N'COLUMN',
@level2name = N'industry_name';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'是否啟用（1=啟用、0=停用）',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'stop_industry',
@level2type = N'COLUMN',
@level2name = N'is_enabled';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'暫停服務開始時間',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'stop_industry',
@level2type = N'COLUMN',
@level2name = N'starttime';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'暫停服務結束時間',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'stop_industry',
@level2type = N'COLUMN',
@level2name = N'endtime';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'建立時間（UTC）',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'stop_industry',
@level2type = N'COLUMN',
@level2name = N'created_at';

EXEC sys.sp_addextendedproperty @name = N'MS_Description',
@value = N'最後更新時間（UTC）',
@level0type = N'SCHEMA',
@level0name = N'dbo',
@level1type = N'TABLE',
@level1name = N'stop_industry',
@level2type = N'COLUMN',
@level2name = N'updated_at';

-- 範例資料：將原本 appsettings.json 中的 reverse proxy 設定搬到 SQL
INSERT INTO
    dbo.proxy_cluster (
        cluster_id,
        cluster_name,
        is_enabled
    )
VALUES (
        N'target-web1',
        N'target-web1',
        1
    ),
    (
        N'target-web2',
        N'target-web2',
        1
    );

INSERT INTO
    dbo.proxy_destination (
        cluster_id,
        destination_name,
        destination_address,
        is_enabled
    )
VALUES (
        N'target-web1',
        N'destination1',
        N'http://sso-poc-target-web1/',
        1
    ),
    (
        N'target-web2',
        N'destination1',
        N'http://sso-poc-target-web2/',
        1
    );

INSERT INTO
    dbo.proxy_route (
        route_name,
        cluster_id,
        route_order,
        match_path,
        match_hosts,
        is_enabled,
        require_token,
        bypass_path_patterns
    )
VALUES (
        N'test1-route',
        N'target-web1',
        100,
        N'/{**catch-all}',
        N'test1.gd.com',
        1,
        1,
        NULL
    ),
    (
        N'test2-route',
        N'target-web2',
        100,
        N'/{**catch-all}',
        N'test2.gd.com',
        1,
        1,
        NULL
    );

-- 初始業種主檔資料
INSERT INTO
    dbo.industries (
        industry_id,
        industry_name,
        sort_order,
        is_enabled
    )
VALUES (
        N'STK',
        N'證券',
        10,
        1
    ),
    (
        N'FUT',
        N'期權',
        20,
        1
    ),
    (
        N'SUBBROKERAGE',
        N'複委託',
        30,
        1
    ),
    (
        N'FINANCE',
        N'財管',
        40,
        1
    );

-- 既有資料表欄位升級（Idempotent：為既有 dbo.proxy_route 補齊 require_token 與 bypass_path_patterns）
IF COL_LENGTH(N'dbo.proxy_route', N'require_token') IS NULL
BEGIN
    ALTER TABLE dbo.proxy_route
    ADD require_token BIT NOT NULL
        CONSTRAINT DF_proxy_route_require_token DEFAULT (1);
END;
GO

IF COL_LENGTH(N'dbo.proxy_route', N'bypass_path_patterns') IS NULL
BEGIN
    ALTER TABLE dbo.proxy_route
    ADD bypass_path_patterns NVARCHAR(MAX) NULL;
END;
GO

IF NOT EXISTS (
    SELECT 1
    FROM sys.extended_properties AS ep
    INNER JOIN sys.columns AS c
        ON ep.major_id = c.object_id
       AND ep.minor_id = c.column_id
    WHERE ep.class = 1
      AND ep.major_id = OBJECT_ID(N'dbo.proxy_route')
      AND c.name = N'require_token'
      AND ep.name = N'MS_Description'
)
BEGIN
    EXEC sys.sp_addextendedproperty
        @name = N'MS_Description',
        @value = N'是否需要 Token 才能通過（1=需驗證[預設]、0=免驗證）',
        @level0type = N'SCHEMA',
        @level0name = N'dbo',
        @level1type = N'TABLE',
        @level1name = N'proxy_route',
        @level2type = N'COLUMN',
        @level2name = N'require_token';
END;
GO

IF NOT EXISTS (
    SELECT 1
    FROM sys.extended_properties AS ep
    INNER JOIN sys.columns AS c
        ON ep.major_id = c.object_id
       AND ep.minor_id = c.column_id
    WHERE ep.class = 1
      AND ep.major_id = OBJECT_ID(N'dbo.proxy_route')
      AND c.name = N'bypass_path_patterns'
      AND ep.name = N'MS_Description'
)
BEGIN
    EXEC sys.sp_addextendedproperty
        @name = N'MS_Description',
        @value = N'免驗證路徑樣式清單（Regex，每行一筆，僅 require_token=1 時生效）',
        @level0type = N'SCHEMA',
        @level0name = N'dbo',
        @level1type = N'TABLE',
        @level1name = N'proxy_route',
        @level2type = N'COLUMN',
        @level2name = N'bypass_path_patterns';
END;
GO

-- CRUD 查詢範例：
-- SELECT industry_id, industry_name, sort_order, is_enabled FROM dbo.industries WHERE is_enabled = 1 ORDER BY sort_order, industry_id;
-- SELECT cluster_id, cluster_name, is_enabled FROM dbo.proxy_cluster ORDER BY cluster_name;
-- SELECT route_name, cluster_id, route_order, match_path, match_hosts, require_token, bypass_path_patterns FROM dbo.proxy_route WHERE is_enabled = 1 ORDER BY route_order;
-- SELECT cluster_id, destination_name, destination_address FROM dbo.proxy_destination WHERE is_enabled = 1 ORDER BY cluster_id, destination_name;